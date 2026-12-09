using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record CopiedAssetResult(string RelativeAssetPath, bool AlreadyExisted);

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
    DateTimeOffset LastWriteTimeUtc);

public interface IWorkspacePdfDiscoveryService
{
    Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        CancellationToken cancellationToken = default);
}

public sealed record ResolvedMediaWorkspace(string WorkspaceId, string StorageDirectory);

public sealed record ResolvedMediaWorkspaceAssets(
    string WorkspaceId,
    string StorageDirectory,
    IReadOnlySet<string> ReferencedAssets);

public interface IWorkspaceDirectoryResolver
{
    Task<Result<ResolvedMediaWorkspace>> ResolveWorkspaceAsync(
        string workspaceAddress,
        CancellationToken cancellationToken = default);
}

public interface IWorkspaceAssetReferenceQuery
{
    Task<Result<ResolvedMediaWorkspaceAssets>> ResolveReferencedAssetsAsync(
        string workspaceAddress,
        CancellationToken cancellationToken = default);
}
