namespace CaratFlow.Api.Common.Clients;

/// <summary>
/// Bound from the <c>Client</c> config section (D13). Each client gets its own capsule (API + databases), so a
/// deployment names its one client: <c>Client__Code=ACME</c> (environment variable) or <c>Client:Code</c>.
/// <list type="bullet">
/// <item>Set: single-client mode. Sign-in needs no client code (another code is refused) and a token for any
/// other client is rejected.</item>
/// <item>Not set: every client in the control DB can sign in with its code (the tests, a future shared host).</item>
/// </list>
/// The code must match <c>control.client.code</c> and never change once PANs are stored (it feeds the PAN keys).
/// </summary>
public sealed class ClientModeOptions
{
    public const string Section = "Client";

    public string? Code { get; set; }

    /// <summary>The configured client code, normalised like stored codes; null when not in single-client mode.</summary>
    public string? SingleClientCode => string.IsNullOrWhiteSpace(Code) ? null : Code.Trim().ToUpperInvariant();
}
