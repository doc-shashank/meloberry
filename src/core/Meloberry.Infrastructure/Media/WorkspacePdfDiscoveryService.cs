using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Discovers PDFs linked in the managed session's Upload Vault as well as loose PDFs inside
/// a workspace directory (top-level and shallow non-hidden subdirectories).
/// </summary>
public sealed class WorkspacePdfDiscoveryService(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IUploadVaultStore? uploadVaultStore = null,
    MeloberryStorageOptions? storageOptions = null)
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
        CancellationToken cancellationToken = default) =>
        DiscoverPdfsAsync(directory, sessionId: null, cancellationToken);

    public async Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        string? sessionId,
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
            return Array.Empty<DiscoveredWorkspacePdfDto>();
        }

        var results = new List<DiscoveredWorkspacePdfDto>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Surface Vault-linked PDFs if sessionId is provided or targetDir is a managed session folder
        if (uploadVaultStore is not null && storageOptions is not null)
        {
            var effectiveSessionId = !string.IsNullOrWhiteSpace(sessionId)
                ? sessionId.Trim()
                : TryExtractManagedSessionId(targetDir, storageOptions.SessionsDirectory);
            if (!string.IsNullOrWhiteSpace(effectiveSessionId))
            {
                var links = await uploadVaultStore.ListSessionUploadsAsync(effectiveSessionId, cancellationToken);
                foreach (var link in links)
                {
                    if (!string.Equals(link.MediaKind, "pdf", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var vaultPath = await uploadVaultStore.ResolveVaultFilePathAsync(link.Sha256, cancellationToken);
                    if (string.IsNullOrWhiteSpace(vaultPath) || !seenPaths.Add(vaultPath))
                        continue;

                    results.Add(new DiscoveredWorkspacePdfDto(
                        FileName: link.DisplayName,
                        FullPath: vaultPath,
                        RelativePath: $"vault/{link.AssetAlias}",
                        SizeBytes: link.ByteLength,
                        LastWriteTimeUtc: link.LinkedAtUtc,
                        Source: "vault",
                        Sha256: link.Sha256,
                        MelomgCacheKey: link.MelomgCacheKey));
                }
            }
        }

        // 2. Scan workspace directory for loose PDFs on disk
        if (Directory.Exists(targetDir))
        {
            var diskResults = new List<DiscoveredWorkspacePdfDto>();
            ScanDirectory(targetDir, targetDir, depth: 0, diskResults, cancellationToken);

            foreach (var item in diskResults
                .OrderByDescending(static i => !i.RelativePath.Contains('/', StringComparison.Ordinal))
                .ThenBy(static i => i.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                if (seenPaths.Add(item.FullPath))
                    results.Add(item);
            }
        }

        return results;
    }

    private static string? TryExtractManagedSessionId(string targetDir, string sessionsDirectory)
    {
        try
        {
            var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir));
            var fullSessions = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sessionsDirectory));
            if (fullTarget.StartsWith(fullSessions + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var rel = fullTarget[(fullSessions.Length + 1)..];
                var firstSep = rel.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
                return firstSep > 0 ? rel[..firstSep] : rel;
            }
        }
        catch { }

        return null;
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
                    LastWriteTimeUtc: new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    Source: "workspace"));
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
