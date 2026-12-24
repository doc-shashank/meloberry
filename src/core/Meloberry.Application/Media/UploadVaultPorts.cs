using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record VaultAssetRecord(
    string Sha256,
    string Extension,
    string MediaKind,
    long ByteLength,
    DateTimeOffset CreatedAtUtc,
    string? MelomgCacheKey = null);

public sealed record SessionUploadLink(
    string SessionId,
    string AssetAlias,
    string Sha256,
    string DisplayName,
    string Role,
    string MediaKind,
    long ByteLength,
    DateTimeOffset LinkedAtUtc);

public sealed record VaultIngestResult(
    string Sha256,
    string VaultFilePath,
    string AssetAlias,
    string DisplayName,
    string MediaKind,
    long ByteLength,
    bool Deduplicated);

public sealed record VaultCleanupResult(
    int RemovedAssetCount,
    long ReclaimedBytes);

/// <summary>
/// Cross-session, content-addressed uploads vault keyed by full 64-character SHA-256 hashes
/// with reference-counted session links so identical uploads are never duplicated on disk.
/// </summary>
public interface IUploadVaultStore
{
    Task<Result<VaultIngestResult>> IngestFileAsync(
        string sourceFilePath,
        string? sessionId = null,
        string role = "source",
        CancellationToken cancellationToken = default);

    Task<string?> ResolveVaultFilePathAsync(
        string sha256,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionUploadLink>> ListSessionUploadsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<VaultCleanupResult> UnlinkSessionAsync(
        string sessionId,
        bool pruneOrphans = true,
        CancellationToken cancellationToken = default);

    Task<VaultCleanupResult> PruneOrphanedAssetsAsync(
        CancellationToken cancellationToken = default);

    Task<int> MaterializeSessionUploadsToDirectoryAsync(
        string sessionId,
        string targetDirectory,
        CancellationToken cancellationToken = default);

    Task<string?> GetMelomgCacheKeyAsync(
        string sha256,
        CancellationToken cancellationToken = default);

    Task SetMelomgCacheKeyAsync(
        string sha256,
        string cacheKey,
        CancellationToken cancellationToken = default);
}
