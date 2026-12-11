using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record AddAssetCommand(
    string? WorkspaceAddress,
    string SourceFilePath,
    string? TargetDirectory = null,
    string Kind = "image");

public sealed record AddAssetResponse(
    string WorkspaceId,
    string RelativeAssetPath,
    string FullPath,
    bool AlreadyExisted);

public sealed class AddAssetHandler(
    IWorkspaceDirectoryResolver workspaceResolver,
    IContentInspector contentInspector,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<AddAssetResponse>> HandleAsync(AddAssetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.SourceFilePath))
            return new Error("Cli.InvalidArgs", "Asset source file path is required.", ErrorType.Validation);

        var normalizedKind = string.IsNullOrWhiteSpace(command.Kind) ? "image" : command.Kind.Trim().ToLowerInvariant();
        if (normalizedKind is not ("image" or "markdown" or "auto"))
            return new Error("Cli.InvalidArgs", $"Invalid --kind '{command.Kind}'. Use 'image', 'markdown', or 'auto'.", ErrorType.Validation);

        string storageDir;
        string workspaceId;
        if (!string.IsNullOrWhiteSpace(command.TargetDirectory))
        {
            storageDir = workingDirectoryProvider.NormalizeDirectoryPath(command.TargetDirectory);
            workspaceId = Path.GetFileName(storageDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        else if (!string.IsNullOrWhiteSpace(command.WorkspaceAddress))
        {
            var resolved = await workspaceResolver.ResolveWorkspaceAsync(command.WorkspaceAddress, cancellationToken);
            if (!resolved.IsSuccess) return resolved.Error!;
            storageDir = resolved.Value.StorageDirectory;
            workspaceId = resolved.Value.WorkspaceId;
        }
        else
        {
            return new Error("Cli.InvalidArgs", "Provide either a workspace address or '--dir <targetDir>'.", ErrorType.Validation);
        }

        var sourceFull = Path.GetFullPath(command.SourceFilePath);

        bool useMarkdown;
        if (normalizedKind == "markdown")
        {
            useMarkdown = true;
        }
        else if (normalizedKind == "auto")
        {
            var ext = Path.GetExtension(sourceFull);
            useMarkdown = string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            useMarkdown = false;
        }

        var copyRes = useMarkdown
            ? await contentInspector.CopyAndVerifyMarkdownNoteWithStatusAsync(sourceFull, storageDir, cancellationToken)
            : await contentInspector.CopyAndVerifyImageWithStatusAsync(sourceFull, storageDir, cancellationToken);

        if (!copyRes.IsSuccess) return copyRes.Error!;

        var fullAssetPath = Path.GetFullPath(Path.Combine(storageDir, copyRes.Value.RelativeAssetPath.Replace('/', Path.DirectorySeparatorChar)));
        return new AddAssetResponse(workspaceId, copyRes.Value.RelativeAssetPath, fullAssetPath, copyRes.Value.AlreadyExisted);
    }
}
