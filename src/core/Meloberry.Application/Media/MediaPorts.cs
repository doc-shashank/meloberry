using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record CopiedAssetResult(string RelativeAssetPath, bool AlreadyExisted);

public sealed record ImageDimensions(int Width, int Height);

public sealed record ImageOptimizationOptions(
    int MaxDimensionPx = 1920,
    int JpegQuality = 85,
    bool ConvertLargePngPhotosToJpeg = false);

public sealed record ImageOptimizationResult(
    string OutputFilePath,
    string OutputExtension,
    long OriginalBytes,
    long OptimizedBytes,
    int OriginalWidth,
    int OriginalHeight,
    int OptimizedWidth,
    int OptimizedHeight,
    bool WasModified)
{
    public long SavedBytes => Math.Max(0, OriginalBytes - OptimizedBytes);
}

public sealed record ThumbnailResult(
    string ThumbnailFilePath,
    int Width,
    int Height,
    bool FromCache);

public interface IImageProcessor
{
    bool IsSupported { get; }

    Task<Result<ImageDimensions>> ProbeDimensionsAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<Result<ThumbnailResult>> GetOrCreateThumbnailAsync(
        string sourceFilePath,
        string cacheKey,
        int maxDimensionPx = 320,
        CancellationToken cancellationToken = default);

    Task<Result<ImageOptimizationResult>> OptimizeImageAsync(
        string sourceFilePath,
        string destinationDirectory,
        ImageOptimizationOptions? options = null,
        CancellationToken cancellationToken = default);
}

public sealed class NullImageProcessor : IImageProcessor
{
    private static readonly Error UnsupportedError = new(
        "Media.ImageProcessingUnavailable",
        "Image resizing and thumbnail generation are not available in this host.",
        ErrorType.Failure);

    public bool IsSupported => false;

    public Task<Result<ImageDimensions>> ProbeDimensionsAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<ImageDimensions>.Failure(UnsupportedError));

    public Task<Result<ThumbnailResult>> GetOrCreateThumbnailAsync(string sourceFilePath, string cacheKey, int maxDimensionPx = 320, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<ThumbnailResult>.Failure(UnsupportedError));

    public Task<Result<ImageOptimizationResult>> OptimizeImageAsync(string sourceFilePath, string destinationDirectory, ImageOptimizationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<ImageOptimizationResult>.Failure(UnsupportedError));
}

public interface IContentInspector : IStoredAssetVerifier
{
    Task<Result<string>> CopyAndVerifyImageAsync(
        string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default);

    async Task<Result<CopiedAssetResult>> CopyAndVerifyImageWithStatusAsync(
        string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default)
    {
        var res = await CopyAndVerifyImageAsync(sourceImagePath, workspaceStorageDirectory, cancellationToken);
        return res.IsSuccess ? new CopiedAssetResult(res.Value, false) : res.Error!;
    }

    /// <summary>
    /// Stages an image that has already been magic-byte verified and SHA-256 hashed in the Uploads Vault,
    /// avoiding redundant full-file verification and hashing.
    /// </summary>
    Task<Result<CopiedAssetResult>> CopyVerifiedVaultImageAsync(
        string vaultFilePath,
        string preferredDisplayName,
        string sha256,
        string workspaceStorageDirectory,
        CancellationToken cancellationToken = default) =>
        CopyAndVerifyImageWithStatusAsync(vaultFilePath, workspaceStorageDirectory, cancellationToken);

    Task<Result<CopiedAssetResult>> CopyAndVerifyMarkdownNoteWithStatusAsync(
        string sourceMarkdownPath, string workspaceStorageDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<CopiedAssetResult>.Failure(
            new Error("Asset.MarkdownNotSupported", "Markdown note staging is not supported by this content inspector.", ErrorType.Failure)));
}

public sealed record DiscoveredWorkspacePdfDto(
    string FileName,
    string FullPath,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteTimeUtc,
    string Source = "workspace",
    string? Sha256 = null,
    string? MelomgCacheKey = null);

public interface IWorkspacePdfDiscoveryService
{
    Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        string? sessionId,
        CancellationToken cancellationToken = default) =>
        DiscoverPdfsAsync(directory, cancellationToken);
}

public sealed record ResolvedMediaWorkspace(string WorkspaceId, string StorageDirectory);

public interface IWorkspaceDirectoryResolver
{
    Task<Result<ResolvedMediaWorkspace>> ResolveWorkspaceAsync(
        string workspaceAddress,
        CancellationToken cancellationToken = default);
}
