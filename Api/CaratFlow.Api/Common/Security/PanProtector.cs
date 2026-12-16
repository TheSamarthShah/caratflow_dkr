using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Common.Security;

/// <summary>What goes into core.parties: <c>pan_enc</c>, <c>pan_hmac</c>, <c>pan_last4</c>.</summary>
public sealed record ProtectedPan(byte[] Ciphertext, byte[] Hmac, string Last4);

/// <summary>
/// D7: PAN encryption (AES-256-GCM) and lookup hashing (HMAC-SHA256).
/// Every method takes the client code: keys are derived per client (HKDF), so one client's data can't be
/// decrypted with another's key, and the same PAN gives different HMACs in different clients (no linking).
/// The client code is part of the key derivation: a client's code must never be renamed.
/// </summary>
public interface IPanProtector
{
    /// <summary>Validates, normalizes and encrypts. Throws 422 <c>PAN_INVALID</c> for a malformed PAN.</summary>
    ProtectedPan Protect(string clientCode, string pan);

    /// <summary>Decrypts <c>pan_enc</c>. Throws 500 <c>PAN_DECRYPT_FAILED</c> (never the data) on any failure.</summary>
    string Unprotect(string clientCode, byte[] ciphertext);

    /// <summary>The <c>pan_hmac</c> to search for: <c>WHERE pan_hmac = @hash</c>.</summary>
    byte[] LookupHash(string clientCode, string pan);
}

/// <summary>
/// Ciphertext layout: <c>[key id:1][nonce:12][ciphertext:n][tag:16]</c>.
/// The key id byte says which master key encrypted the row, so keys can be rotated: add a new id, make it
/// active, re-encrypt rows at leisure; old rows stay readable while their id is still configured.
/// The key id is also authenticated (part of the AAD), so it can't be swapped to point at another key.
/// </summary>
[Singleton]
public sealed partial class PanProtector : IPanProtector
{
    private const int NonceSize = 12;   // AES-GCM standard nonce: random per encryption
    private const int TagSize = 16;     // full 128-bit authentication tag
    private const int HeaderSize = 1 + NonceSize;

    private readonly byte _activeKeyId;
    private readonly Dictionary<byte, byte[]> _masterKeys;
    private readonly byte[] _hmacMasterKey;

    public PanProtector(IOptions<PanOptions> options)
    {
        var o = options.Value;
        var result = new PanOptionsValidator().Validate(null, o);
        if (result.Failed) throw new InvalidOperationException(result.FailureMessage);

        _activeKeyId = (byte)o.ActiveKeyId;
        _masterKeys = o.Keys.ToDictionary(
            kv => byte.Parse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture),
            kv => Convert.FromBase64String(kv.Value));
        _hmacMasterKey = Convert.FromBase64String(o.HmacKey);
    }

    public ProtectedPan Protect(string clientCode, string pan)
    {
        var normalized = Normalize(pan);
        var plaintext = Encoding.ASCII.GetBytes(normalized);

        var output = new byte[HeaderSize + plaintext.Length + TagSize];
        output[0] = _activeKeyId;
        var nonce = output.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce); // a nonce must never repeat under one key: random 96 bits is the standard way

        var key = DeriveKey(_masterKeys[_activeKeyId], "pan-enc", clientCode);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext,
                output.AsSpan(HeaderSize, plaintext.Length),
                output.AsSpan(HeaderSize + plaintext.Length, TagSize),
                Aad(_activeKeyId));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key); // don't leave derived keys lying in memory
        }

        return new ProtectedPan(output, Hash(clientCode, normalized), normalized[^4..]);
    }

    public string Unprotect(string clientCode, byte[] ciphertext)
    {
        if (ciphertext is null || ciphertext.Length <= HeaderSize + TagSize) Fail("too short");

        var keyId = ciphertext[0];
        if (!_masterKeys.TryGetValue(keyId, out var master)) Fail($"unknown key id {keyId}");

        var length = ciphertext.Length - HeaderSize - TagSize;
        var plaintext = new byte[length];
        var key = DeriveKey(master, "pan-enc", clientCode);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                ciphertext.AsSpan(1, NonceSize),
                ciphertext.AsSpan(HeaderSize, length),
                ciphertext.AsSpan(HeaderSize + length, TagSize),
                plaintext,
                Aad(keyId));
        }
        catch (CryptographicException ex)
        {
            // Wrong key, wrong client, or tampered bytes: GCM can't tell which, and neither do we.
            Fail("authentication failed", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return Encoding.ASCII.GetString(plaintext);
    }

    public byte[] LookupHash(string clientCode, string pan) => Hash(clientCode, Normalize(pan));

    /// <summary>Upper-case, no spaces, format AAAAA9999A. Throws 422 <c>PAN_INVALID</c>.</summary>
    public static string Normalize(string? pan)
    {
        var normalized = (pan ?? "").Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (!PanFormat().IsMatch(normalized)) AppErrors.Validation(MessageCodes.PanInvalid, field: "pan");
        return normalized;
    }

    /// <summary>For display: <c>XXXXXX123A</c>.</summary>
    public static string Mask(string? last4) => string.IsNullOrEmpty(last4) ? "" : "XXXXXX" + last4;

    private byte[] Hash(string clientCode, string normalized)
    {
        var key = DeriveKey(_hmacMasterKey, "pan-hmac", clientCode);
        try
        {
            return HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(normalized));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// HKDF (RFC 5869) turns one master key into independent keys per purpose and client. Knowing one
    /// client's derived key reveals nothing about the master or another client's key.
    /// </summary>
    private static byte[] DeriveKey(byte[] master, string purpose, string clientCode)
    {
        if (string.IsNullOrWhiteSpace(clientCode)) throw new ArgumentException("Client code is required.", nameof(clientCode));
        var info = Encoding.UTF8.GetBytes($"caratflow:{purpose}:v1:{clientCode.Trim().ToUpperInvariant()}");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, salt: [], info: info);
    }

    private static byte[] Aad(byte keyId) => [keyId, .. "caratflow:pan"u8];

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string reason, Exception? inner = null) =>
        // The reason travels in the inner exception, which is logged (500s are) but never sent to the client.
        // It never contains the PAN or a key.
        throw new AppException(MessageCodes.PanDecryptFailed, StatusCodes.Status500InternalServerError,
            innerException: new CryptographicException($"PAN decryption failed: {reason}.", inner));

    /// <summary>5 letters, 4 digits, 1 letter. [GeneratedRegex] builds the matcher at compile time.</summary>
    [GeneratedRegex("^[A-Z]{5}[0-9]{4}[A-Z]$")]
    private static partial Regex PanFormat();
}
