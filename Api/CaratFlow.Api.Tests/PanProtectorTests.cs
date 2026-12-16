using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Tests;

/// <summary>D7: PAN encryption, lookup hash and clean failures. Keys are random per run.</summary>
public sealed class PanProtectorTests
{
    private const string Pan = "ABCDE1234F";
    private const string ClientCode = "CLA";

    private static readonly string Key1 = CaratFlowApp.NewKey();
    private static readonly string Key2 = CaratFlowApp.NewKey();
    private static readonly string HmacKey = CaratFlowApp.NewKey();

    private static PanProtector Protector(int active = 1, string? hmac = null, params (string Id, string Key)[] keys)
    {
        if (keys.Length == 0) keys = [("1", Key1)];
        return new PanProtector(Options.Create(new PanOptions
        {
            ActiveKeyId = active,
            Keys = keys.ToDictionary(k => k.Id, k => k.Key),
            HmacKey = hmac ?? HmacKey,
        }));
    }

    [Fact]
    public void Round_trip_returns_the_normalized_pan()
    {
        var p = Protector();
        var stored = p.Protect(ClientCode, " abcde 1234f ");

        Assert.Equal(Pan, p.Unprotect(ClientCode, stored.Ciphertext));
        Assert.Equal("234F", stored.Last4);
        Assert.Equal("XXXXXX234F", PanProtector.Mask(stored.Last4));
    }

    [Fact]
    public void Ciphertext_carries_the_key_id_and_a_fresh_nonce_while_the_hmac_is_stable()
    {
        var p = Protector();
        var a = p.Protect(ClientCode, Pan);
        var b = p.Protect(ClientCode, Pan);

        Assert.Equal(1, a.Ciphertext[0]);                          // key id byte
        Assert.Equal(1 + 12 + Pan.Length + 16, a.Ciphertext.Length); // [id][nonce][ct][tag]
        Assert.NotEqual(a.Ciphertext, b.Ciphertext);               // random nonce: same PAN, different bytes
        Assert.Equal(a.Hmac, b.Hmac);                              // ...but the same lookup hash
        Assert.Equal(32, a.Hmac.Length);
        Assert.Equal(a.Hmac, p.LookupHash(ClientCode, "abcde1234f"));
        Assert.DoesNotContain("1234", System.Text.Encoding.ASCII.GetString(a.Ciphertext));
    }

    [Fact]
    public void Keys_are_per_client_so_another_client_cannot_decrypt_or_link()
    {
        var p = Protector();
        var stored = p.Protect(ClientCode, Pan);

        Assert.NotEqual(stored.Hmac, p.LookupHash("CLB", Pan));
        AssertDecryptFails(() => p.Unprotect("CLB", stored.Ciphertext));
    }

    [Fact]
    public void Wrong_key_fails_cleanly_without_revealing_anything()
    {
        var stored = Protector().Protect(ClientCode, Pan);
        var wrong = Protector(keys: [("1", Key2)]);

        var ex = AssertDecryptFails(() => wrong.Unprotect(ClientCode, stored.Ciphertext));
        Assert.DoesNotContain(Pan, ex.ToString());
        Assert.DoesNotContain(Key1, ex.ToString());
    }

    [Fact]
    public void Tampered_truncated_or_unknown_key_id_ciphertexts_fail_cleanly()
    {
        var p = Protector();
        var stored = p.Protect(ClientCode, Pan).Ciphertext;

        var flipped = (byte[])stored.Clone();
        flipped[15] ^= 0x01;
        AssertDecryptFails(() => p.Unprotect(ClientCode, flipped));

        var otherId = (byte[])stored.Clone();
        otherId[0] = 7;
        AssertDecryptFails(() => p.Unprotect(ClientCode, otherId));

        AssertDecryptFails(() => p.Unprotect(ClientCode, stored[..20]));
        AssertDecryptFails(() => p.Unprotect(ClientCode, []));
    }

    [Fact]
    public void Rotation_reads_old_rows_and_writes_with_the_new_key()
    {
        var oldRow = Protector().Protect(ClientCode, Pan);
        var rotated = Protector(active: 2, keys: [("1", Key1), ("2", Key2)]);

        Assert.Equal(Pan, rotated.Unprotect(ClientCode, oldRow.Ciphertext));
        var newRow = rotated.Protect(ClientCode, Pan);
        Assert.Equal(2, newRow.Ciphertext[0]);
        Assert.Equal(oldRow.Hmac, newRow.Hmac); // the HMAC key did not change, so lookups keep working
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCDE1234")]
    [InlineData("ABCD12345F")]
    [InlineData("ABCDE1234FF")]
    public void Malformed_pan_is_a_validation_error(string pan)
    {
        var ex = Assert.Throws<AppException>(() => Protector().Protect(ClientCode, pan));
        Assert.Equal(422, ex.StatusCode);
        Assert.Equal((MessageCodes.PanInvalid, "pan"), (ex.Errors.Single().MessageCode, ex.Errors.Single().Field));
    }

    [Fact]
    public void Missing_or_malformed_keys_are_refused_without_echoing_them()
    {
        var missing = Assert.Throws<InvalidOperationException>(() => new PanProtector(Options.Create(new PanOptions())));
        Assert.Contains("Pan:ActiveKeyId", missing.Message);
        Assert.Contains("Pan:HmacKey", missing.Message);

        const string shortKey = "c2hvcnQ="; // base64 of "short"
        var bad = Assert.Throws<InvalidOperationException>(() => Protector(keys: [("1", shortKey)]));
        Assert.Contains("Pan:Keys:1", bad.Message);
        Assert.DoesNotContain(shortKey, bad.Message);
    }

    private static AppException AssertDecryptFails(Action act)
    {
        var ex = Assert.Throws<AppException>(act);
        Assert.Equal(500, ex.StatusCode);
        Assert.Equal(MessageCodes.PanDecryptFailed, ex.Errors.Single().MessageCode);
        Assert.Null(ex.Errors.Single().Parameters); // nothing about the failure reaches the client
        return ex;
    }
}

/// <summary>PAN columns in a real client database (script 104): store, find by HMAC, read back.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class PanStorageTests(PostgresFixture db)
{
    private readonly PanProtector _protector = new(Options.Create(new PanOptions
    {
        ActiveKeyId = 1,
        Keys = new() { ["1"] = CaratFlowApp.PanKey1 },
        HmacKey = CaratFlowApp.PanHmacKey,
    }));

    [Fact]
    public async Task Party_is_found_by_hmac_and_its_pan_decrypts()
    {
        var client = db.ClientA;
        var stored = _protector.Protect(client.Code, "PQRST6789Z");

        await using var conn = db.OpenClient(client);
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, pan_enc, pan_hmac, pan_last4)
            VALUES (@Code, 'PAN holder', @Enc, @Hmac, @Last4)
            RETURNING id
            """, new { Code = $"P-{Guid.NewGuid():N}"[..20], Enc = stored.Ciphertext, stored.Hmac, stored.Last4 });

        // Typed differently at the counter: still an exact match after normalization.
        var found = await conn.QuerySingleAsync<(long Id, byte[] PanEnc)>(
            "SELECT id, pan_enc FROM core.parties WHERE pan_hmac = @Hash",
            new { Hash = _protector.LookupHash(client.Code, "pqrst 6789z") });

        Assert.Equal(id, found.Id);
        Assert.Equal("PQRST6789Z", _protector.Unprotect(client.Code, found.PanEnc));
    }

    [Fact]
    public async Task Pan_columns_are_all_or_none_and_plaintext_columns_are_gone()
    {
        await using var conn = db.OpenClient(db.ClientA);

        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => conn.ExecuteAsync("""
            INSERT INTO core.parties (party_code, name, pan_last4) VALUES (@Code, 'half', '234F')
            """, new { Code = $"P-{Guid.NewGuid():N}"[..20] }));
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, ex.SqlState);

        var columns = (await conn.QueryAsync<string>("""
            SELECT column_name FROM information_schema.columns
            WHERE table_schema = 'core' AND table_name = 'parties'
            """)).ToHashSet();
        Assert.DoesNotContain("pan_number", columns);
        Assert.DoesNotContain("aadhaar_last4", columns);
        Assert.Contains("pan_enc", columns);
    }
}
