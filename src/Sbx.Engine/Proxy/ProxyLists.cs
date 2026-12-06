namespace Sbx.Engine;

/// <summary>The <c>claude-api-only</c> preset's domain lists (spec, Network presets).</summary>
internal static class ProxyLists
{
    /// <summary>HTTPS (<c>CONNECT</c>) targets: Anthropic's API, its telemetry, and OAuth token exchange.</summary>
    public static IReadOnlyList<string> ConnectDomains { get; } =
    [
        "api.anthropic.com",
        "sentry.io",
        "statsigapi.net",
        "platform.claude.com",
    ];

    /// <summary>
    /// Plain-HTTP <c>GET</c> targets: the certificate authorities serving <see cref="ConnectDomains"/>' certificates,
    /// for revocation checks (CRL/OCSP). Checked 2026-12-06: api.anthropic.com — Google Trust Services;
    /// sentry.io — DigiCert; statsigapi.net and platform.claude.com — Let's Encrypt. Revisit when one changes CA.
    /// </summary>
    public static IReadOnlyList<string> HttpDomains { get; } =
    [
        "pki.goog",
        "digicert.com",
        "lencr.org",
    ];

    public static bool IsConnectHostAllowed(string host) => Matches(host, ConnectDomains);

    public static bool IsHttpHostAllowed(string host) => Matches(host, HttpDomains);

    /// <summary>Exact match or a subdomain, ignoring case.</summary>
    static bool Matches(string host, IReadOnlyList<string> domains) =>
        domains.Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
}
