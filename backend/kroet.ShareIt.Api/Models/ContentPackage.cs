namespace kroet.ShareIt.Api.Models;

/// <summary>
/// Represents a package of content items (files and/or text) that can be shared together.
/// </summary>
public record ContentPackage
{
    /// <summary>
    /// Unique identifier for the package.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Three-character server locator for code access, or null for a regular
    /// link. The id remains the cryptographic identifier; clients resolve the
    /// locator to the id before deriving keys or opening the package. The
    /// three-character client secret of the six-character user code is never
    /// stored here.
    /// </summary>
    public string? ShortCode { get; init; }

    /// <summary>
    /// Number of rejected unlock proofs received so far. Only short-code
    /// packages are tracked; reaching the configured limit invalidates the
    /// package.
    /// </summary>
    public int FailedUnlockAttempts { get; init; }

    /// <summary>
    /// Stored unlock-verifier hash (<c>sha256:</c> + lowercase hex of the
    /// SHA-256 over the 32 verifier bytes), or null when the package is not
    /// protected. The raw verifier is only accepted at the API boundary; it
    /// is never stored or logged.
    /// </summary>
    public string? UnlockVerifier { get; init; }

    /// <summary>
    /// Timestamp when the package was created.
    /// </summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Optional identifier of the user who created the package. Null for a
    /// guest package.
    /// </summary>
    public Guid? UserId { get; init; }

    /// <summary>
    /// SHA-256 hash (hex) of the upload token returned once at creation. The
    /// token authorizes adding items to this package. Required so a package
    /// cannot be built without an upload scope: an empty hash satisfies the
    /// column but matches no token, silently locking every upload out.
    /// </summary>
    public required string UploadTokenHash { get; init; }

    /// <summary>
    /// List of contents in this package.
    /// </summary>
    public List<Content>? Contents { get; set; }

    /// <summary>
    /// Number of content items in the package. Package-shell queries populate
    /// this cheaply so response DTOs do not need to load every content row.
    /// </summary>
    public int ItemCount { get; init; }

    /// <summary>
    /// Maximum number of times this package can be accessed.
    /// Null means unlimited access.
    /// </summary>
    public int? MaxAccessCount { get; init; }

    /// <summary>
    /// Current number of times this package has been accessed.
    /// </summary>
    public int CurrentAccessCount { get; init; }

    /// <summary>
    /// Timestamp of the most recent successful access claim. Cleanup uses this
    /// to keep an exhausted package available to its outstanding downloads.
    /// </summary>
    public DateTimeOffset? LastAccessAt { get; init; }

    /// <summary>
    /// Expiration timestamp. Every package expires: an abandoned upload is
    /// swept by the cleanup service without any draft/ready state machine.
    /// </summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>
    /// Gets the remaining number of accesses available.
    /// Null if unlimited.
    /// </summary>
    public int? RemainingAccesses => MaxAccessCount.HasValue
        ? Math.Max(0, MaxAccessCount.Value - CurrentAccessCount)
        : null;

    /// <summary>
    /// Whether the access limit has been reached.
    /// </summary>
    public bool IsAccessLimitReached => MaxAccessCount.HasValue && CurrentAccessCount >= MaxAccessCount.Value;

    /// <summary>
    /// Whether the package has expired.
    /// </summary>
    public bool IsExpired(DateTimeOffset currentTime) => currentTime >= ExpiresAt;
}
