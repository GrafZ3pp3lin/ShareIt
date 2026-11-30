namespace kroet.ShareIt.Api.Configuration;

/// <summary>
/// Configuration for the forward-header trust model. The API runs behind
/// Traefik, which terminates TLS and supplies <c>X-Forwarded-For</c>,
/// <c>X-Forwarded-Proto</c> and <c>X-Forwarded-Host</c>.
/// </summary>
public sealed class ForwardedHeadersSettings : ISettings
{
    /// <summary>
    /// Trust every caller. Only valid for local tooling and tests: a directly
    /// reachable API must not let callers choose their own scheme, host or
    /// client IP. Production rejects this.
    /// </summary>
    public bool TrustAll { get; set; }

    /// <summary>
    /// CIDR ranges whose forwarded headers are accepted. In Production at
    /// least one entry is required and <see cref="TrustAll"/> must be false.
    /// Every maintainer-controlled container on the Docker <c>proxy</c>
    /// network is inside this boundary.
    /// </summary>
    public string[] KnownNetworks { get; set; } = [];

    public static string SectionName => "ForwardedHeaders";
}
