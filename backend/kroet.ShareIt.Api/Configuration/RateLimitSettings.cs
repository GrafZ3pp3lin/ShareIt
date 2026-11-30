using FluentValidation;

namespace kroet.ShareIt.Api.Configuration;

/// <summary>
/// Rate limits for reading a package link, resolving a short code, reading
/// upload limits, owner list/delete requests, downloads and uploads. Every
/// policy is partitioned on the remote IP only (IPv6 by /64), which bounds
/// limiter cardinality; the package id must never become a partition key.
/// </summary>
public sealed class RateLimitSettings : ISettings
{
    /// <summary>
    /// Package reads allowed per remote IP window. Successful unlocks and
    /// failed proof attempts share this budget.
    /// Default: 20.
    /// </summary>
    public int PackageReadPermitLimit { get; set; } = 20;

    /// <summary>
    /// Length of the package-read window in minutes.
    /// Default: 15.
    /// </summary>
    public int PackageReadWindowMinutes { get; set; } = 15;

    /// <summary>
    /// Upload-limit reads allowed per remote IP window.
    /// Default: 60.
    /// </summary>
    public int MetadataPermitLimit { get; set; } = 60;

    /// <summary>
    /// Length of the upload-limits metadata window in minutes.
    /// Default: 15.
    /// </summary>
    public int MetadataWindowMinutes { get; set; } = 15;

    /// <summary>
    /// Owner list/delete requests allowed per remote IP window. The policy is
    /// keyed by IP only because the rate limiter runs before authentication;
    /// per-user partitions would let a self-registered attacker mint fresh
    /// budgets.
    /// Default: 60.
    /// </summary>
    public int OwnerPermitLimit { get; set; } = 60;

    /// <summary>
    /// Length of the owner list/delete window in minutes.
    /// Default: 1.
    /// </summary>
    public int OwnerWindowMinutes { get; set; } = 1;

    /// <summary>
    /// Number of short-code lookups allowed per remote IP window.
    /// Default: 20.
    /// </summary>
    public int ShortCodeLookupPermitLimit { get; set; } = 20;

    /// <summary>
    /// Length of the short-code lookup window in minutes.
    /// Default: 15.
    /// </summary>
    public int ShortCodeLookupWindowMinutes { get; set; } = 15;

    /// <summary>
    /// Download requests allowed per remote IP window. A valid session can
    /// download items repeatedly, so this bounds bandwidth abuse.
    /// Default: 120.
    /// </summary>
    public int DownloadPermitLimit { get; set; } = 120;

    /// <summary>
    /// Length of the download rate-limit window in minutes.
    /// Default: 1.
    /// </summary>
    public int DownloadWindowMinutes { get; set; } = 1;

    /// <summary>
    /// Upload requests allowed per remote IP window. Uploads are one item per
    /// request, so this bounds bulk-upload abuse without throttling normal
    /// use.
    /// Default: 120.
    /// </summary>
    public int UploadPermitLimit { get; set; } = 120;

    /// <summary>
    /// Length of the upload rate-limit window in minutes.
    /// Default: 1.
    /// </summary>
    public int UploadWindowMinutes { get; set; } = 1;

    public static string SectionName => "RateLimitSettings";
}

/// <summary>
/// Names of the rate-limit policies attached to endpoints.
/// </summary>
public static class RateLimitPolicies
{
    /// <summary>
    /// Limits reads of a package link, partitioned on remote IP.
    /// </summary>
    public const string PackageRead = "package-read";

    /// <summary>
    /// Limits reads of the upload limits metadata endpoint, partitioned on
    /// remote IP.
    /// </summary>
    public const string Metadata = "metadata";

    /// <summary>
    /// Limits the authenticated owner list and delete endpoints, partitioned
    /// on remote IP so different accounts from one address share the budget.
    /// </summary>
    public const string Owner = "owner";

    /// <summary>
    /// Limits short-code lookups, partitioned on remote IP only.
    /// </summary>
    public const string ShortCodeLookup = "short-code-lookup";

    /// <summary>
    /// Limits downloads, partitioned on remote IP.
    /// </summary>
    public const string Download = "download";

    /// <summary>
    /// Limits uploads, partitioned on remote IP.
    /// </summary>
    public const string Upload = "upload";
}

public sealed class RateLimitSettingsValidator : AbstractValidator<RateLimitSettings>
{
    public RateLimitSettingsValidator()
    {
        RuleFor(x => x.PackageReadPermitLimit).GreaterThan(0);

        RuleFor(x => x.PackageReadWindowMinutes).GreaterThan(0);

        RuleFor(x => x.MetadataPermitLimit).GreaterThan(0);

        RuleFor(x => x.MetadataWindowMinutes).GreaterThan(0);

        RuleFor(x => x.OwnerPermitLimit).GreaterThan(0);

        RuleFor(x => x.OwnerWindowMinutes).GreaterThan(0);

        RuleFor(x => x.ShortCodeLookupPermitLimit).GreaterThan(0);

        RuleFor(x => x.ShortCodeLookupWindowMinutes).GreaterThan(0);

        RuleFor(x => x.DownloadPermitLimit).GreaterThan(0);

        RuleFor(x => x.DownloadWindowMinutes).GreaterThan(0);

        RuleFor(x => x.UploadPermitLimit).GreaterThan(0);

        RuleFor(x => x.UploadWindowMinutes).GreaterThan(0);
    }
}
