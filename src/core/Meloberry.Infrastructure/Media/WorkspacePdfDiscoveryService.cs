using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Scans a workspace directory (top-level and shallow non-hidden subdirectories) for PDF files.
/// </summary>
public sealed class WorkspacePdfDiscoveryService(IWorkingDirectoryProvider workingDirectoryProvider)
    : IWorkspacePdfDiscoveryService
{
    private const int MaxDepth = 2;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules",
        "bin",
        "obj",
        "artifacts",
        "packages",
        "dist"
    };

    public Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        CancellationToken cancellationToken = default)
    {
        string targetDir;
        try
        {
            targetDir = string.IsNullOrWhiteSpace(directory)
                ? workingDirectoryProvider.GetCurrentDirectory()
                : workingDirectoryProvider.NormalizeDirectoryPath(directory.Trim());
        }
        catch
        {
            return Task.FromResult(Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>.Success(
                Array.Empty<DiscoveredWorkspacePdfDto>()));
        }

        if (!Directory.Exists(targetDir))
        {
            return Task.FromResult(Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>.Success(
                Array.Empty<DiscoveredWorkspacePdfDto>()));
        }

        var results = new List<DiscoveredWorkspacePdfDto>();
        ScanDirectory(targetDir, targetDir, depth: 0, results, cancellationToken);

        var ordered = results
            .OrderByDescending(static item => !item.RelativePath.Contains('/', StringComparison.Ordinal))
            .ThenBy(static item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Task.FromResult(Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>.Success(ordered));
    }

    private static void ScanDirectory(
        string rootDir,
        string currentDir,
        int depth,
        List<DiscoveredWorkspacePdfDto> results,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(currentDir, "*.pdf", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists) continue;

                var rel = Path.GetRelativePath(rootDir, info.FullName).Replace('\\', '/');
                results.Add(new DiscoveredWorkspacePdfDto(
                    FileName: info.Name,
                    FullPath: info.FullName,
                    RelativePath: rel,
                    SizeBytes: info.Length,
                    LastWriteTimeUtc: new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
            }
        }

        if (depth >= MaxDepth)
            return;

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var sub in subDirs)
        {
            var folderName = Path.GetFileName(sub);
            if (string.IsNullOrWhiteSpace(folderName) ||
                folderName.StartsWith('.') ||
                SkippedDirectories.Contains(folderName))
            {
                continue;
            }

            ScanDirectory(rootDir, sub, depth + 1, results, cancellationToken);
        }
    }
}
