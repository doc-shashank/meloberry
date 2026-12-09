using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record CopiedAssetResult(string RelativeAssetPath, bool AlreadyExisted);

public interface IContentInspector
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

    Task<Result> VerifyStoredAssetAsync(
        string workspaceStorageDirectory, string relativeAssetPath, CancellationToken cancellationToken = default);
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
