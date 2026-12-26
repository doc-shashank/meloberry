using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record VaultAssetRecord(
    string Sha256,
    string Extension,
    string MediaKind,
    long ByteLength,
    DateTimeOffset CreatedAtUtc,
    string? PdfCacheKey = null,
    bool IsStandalone = false);

public sealed record SessionUploadLink(
    string SessionId,
    string AssetAlias,
    string Sha256,
    string DisplayName,
    string Role,
    string MediaKind,
    long ByteLength,
    DateTimeOffset LinkedAtUtc,
    string? PdfCacheKey = null);

public sealed record VaultIngestResult(
    string Sha256,
    string VaultFilePath,
    string AssetAlias,
    string DisplayName,
    string MediaKind,
    long ByteLength,
    bool Deduplicated,
    string? PdfCacheKey = null);

public sealed record VaultCleanupResult(
    int RemovedAssetCount,
    long ReclaimedBytes);

public sealed record VaultAssetSessionRef(
    string SessionId,
    string AssetAlias,
    string DisplayName,
    string Role,
    DateTimeOffset LinkedAtUtc,
    string? SessionTitle = null);

public sealed record MediaLibraryAssetDto(
    string Sha256,
    string Extension,
    string MediaKind,
    long ByteLength,
    DateTimeOffset CreatedAtUtc,
    string? PdfCacheKey,
    string VaultFilePath,
    int? PixelWidth,
    int? PixelHeight,
    int ReferenceCount,
    IReadOnlyList<VaultAssetSessionRef> Sessions,
    bool FileExistsOnDisk = true,
    bool IsStandalone = false);

public sealed record MediaLibraryOverviewDto(
    int UniqueAssetCount,
    int TotalReferenceCount,
    long UniqueBytes,
    long LogicalReferencedBytes,
    long SavedBytes,
    int OrphanedAssetCount,
    IReadOnlyList<MediaLibraryAssetDto> Assets);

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
        bool isStandalone = false,
        CancellationToken cancellationToken = default);

    Task<Result> ValidateIngestFileAsync(
        string sourceFilePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success());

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

    Task<string?> GetPdfCacheKeyAsync(
        string sha256,
        CancellationToken cancellationToken = default);

    Task SetPdfCacheKeyAsync(
        string sha256,
        string cacheKey,
        CancellationToken cancellationToken = default);

    Task<VaultAssetRecord?> FindAssetBySha256Async(
        string sha256,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<VaultAssetRecord?>(null);

    Task<VaultAssetRecord?> FindAssetByFileHashAsync(
        string filePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<VaultAssetRecord?>(null);

    Task<MediaLibraryOverviewDto> GetLibraryOverviewAsync(
        string? mediaKindFilter = null,
        string? sessionIdFilter = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new MediaLibraryOverviewDto(0, 0, 0, 0, 0, 0, []));

    Task<VaultCleanupResult> UnlinkSessionAssetAsync(
        string sessionId,
        string sha256,
        bool pruneOrphans = true,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new VaultCleanupResult(0, 0));

    Task<Result<VaultCleanupResult>> DeleteAssetAsync(
        string sha256,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<VaultCleanupResult>.Failure(
            new Error("Vault.Unsupported", "Asset deletion is not supported by this vault store.", ErrorType.Failure)));

    Task<Result<VaultAssetRecord>> ReplaceAssetContentAsync(
        string oldSha256,
        string replacementFilePath,
        string canonicalExtension,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<VaultAssetRecord>.Failure(
            new Error("Vault.Unsupported", "Asset replacement is not supported by this vault store.", ErrorType.Failure)));
}
