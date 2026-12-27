using System.Collections.Concurrent;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Hosting;

namespace Meloberry.Gui.Bridge;

/// <summary>
/// Tracks files and directories explicitly chosen by the user through native Win32 dialogs
/// or WebView2 drag-and-drop so preview mapping can serve user-picked sources without opening
/// arbitrary host filesystem paths to untrusted RPC calls.
/// </summary>
public sealed class ApprovedAssetPathRegistry
{
    private readonly ConcurrentDictionary<string, byte> _approvedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _approvedDirectories = new(StringComparer.OrdinalIgnoreCase);

    public void ApproveFile(string? filePath)
    {
        if (TryNormalizePath(filePath, out var normalized))
            _approvedFiles[normalized] = 0;
    }

    public void ApproveDirectory(string? directoryPath)
    {
        if (TryNormalizePath(directoryPath, out var normalized))
            _approvedDirectories[normalized] = 0;
    }

    public bool IsApprovedFile(string normalizedPath) =>
        _approvedFiles.ContainsKey(normalizedPath);

    public IEnumerable<string> GetApprovedDirectories() => _approvedDirectories.Keys;

    private static bool TryNormalizePath(string? rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
            return false;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Enforces PathConfinement for GUI RPC asset mapping (shell.assets.map) and text preview reads
/// (media.file.readText) against Meloberry AppData, active/registered workspaces, and explicitly
/// user-picked paths.
/// </summary>
public sealed class AssetPathConfinement(
    IStoragePathProvider storagePathProvider,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceRepository workspaceRepository,
    ApprovedAssetPathRegistry? approvedRegistry = null,
    GuiHostOptions? hostOptions = null)
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string PdfPreviewTempRoot =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "meloberry-pdf-preview")));

    public async Task<Result<string>> ValidatePathAsync(
        string? rawPath,
        bool allowDirectory,
        bool allowTempPreview = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
        {
            return new Error(
                "Security.InvalidPath",
                "Path must be non-empty and cannot contain null characters.",
                ErrorType.Validation);
        }

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Error(
                "Security.InvalidPath",
                $"Path '{rawPath}' is not a valid filesystem path.",
                ErrorType.Validation);
        }

        if (!allowDirectory && approvedRegistry?.IsApprovedFile(fullPath) == true)
            return Result<string>.Success(fullPath);

        if (IsStrictlyInsideOrSameRoot(storagePathProvider.AppDataDirectory, fullPath))
            return Result<string>.Success(fullPath);

        if (!string.IsNullOrWhiteSpace(activeWorkspaceDirectory.ActiveDirectory) &&
            IsStrictlyInsideOrSameRoot(activeWorkspaceDirectory.ActiveDirectory, fullPath))
        {
            return Result<string>.Success(fullPath);
        }

        if (!string.IsNullOrWhiteSpace(hostOptions?.InitialWorkspaceDirectory) &&
            IsStrictlyInsideOrSameRoot(hostOptions.InitialWorkspaceDirectory, fullPath))
        {
            return Result<string>.Success(fullPath);
        }

        if (allowTempPreview && IsStrictlyInsideOrSameRoot(PdfPreviewTempRoot, fullPath))
            return Result<string>.Success(fullPath);

        if (approvedRegistry is not null)
        {
            foreach (var approvedDir in approvedRegistry.GetApprovedDirectories())
            {
                if (IsStrictlyInsideOrSameRoot(approvedDir, fullPath))
                    return Result<string>.Success(fullPath);
            }
        }

        var workspaces = await workspaceRepository.ListWorkspacesAsync(
            directoryFilter: null,
            includeAll: true,
            cancellationToken: cancellationToken);
        foreach (var ws in workspaces)
        {
            if (!string.IsNullOrWhiteSpace(ws.StorageDirectory) &&
                IsStrictlyInsideOrSameRoot(ws.StorageDirectory, fullPath))
            {
                return Result<string>.Success(fullPath);
            }
        }

        return new Error(
            "Security.PathOutsideAllowedRoots",
            $"Path '{rawPath}' is outside allowed Meloberry AppData and workspace roots.",
            ErrorType.Validation);
    }

    private static bool IsStrictlyInsideOrSameRoot(string rootDirectory, string candidateFullPath)
    {
        if (!PathConfinement.IsSameOrInsideDirectory(rootDirectory, candidateFullPath))
            return false;

        // Also ensure reparse points / symlinks inside an allowed root cannot escape outside it.
        if (!PathConfinement.TryResolveRealPathAllowingMissingTail(rootDirectory, out var rootReal) ||
            !PathConfinement.TryResolveRealPathAllowingMissingTail(candidateFullPath, out var candidateReal))
        {
            return false;
        }

        var realPrefix = rootReal.EndsWith(Path.DirectorySeparatorChar)
            ? rootReal
            : rootReal + Path.DirectorySeparatorChar;
        return string.Equals(candidateReal, rootReal, PathComparison) ||
               candidateReal.StartsWith(realPrefix, PathComparison);
    }
}
