using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

internal static class DraftAssetMaterializer
{
    public static async Task MaterializeReferencedAssetsAsync(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string>? relativeAssets,
        bool requiresPlaceholderImage,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destDir);
        if (requiresPlaceholderImage)
        {
            var phPath = Path.Combine(destDir, "assets", "placeholder.png");
            Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
            if (!File.Exists(phPath))
                await File.WriteAllBytesAsync(phPath, ScaffoldGenerator.PlaceholderPngBytes, ct);
        }

        CopyReferencedAssets(destDir, sourceBaseDir, relativeAssets);
    }

    public static void MaterializeReferencedAssetsSync(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string>? relativeAssets,
        bool requiresPlaceholderImage)
    {
        Directory.CreateDirectory(destDir);
        if (requiresPlaceholderImage)
        {
            var phPath = Path.Combine(destDir, "assets", "placeholder.png");
            Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
            if (!File.Exists(phPath))
                File.WriteAllBytes(phPath, ScaffoldGenerator.PlaceholderPngBytes);
        }

        CopyReferencedAssets(destDir, sourceBaseDir, relativeAssets);
    }

    public static int CopyWorkspaceAssetsDirectory(string sourceStorageDir, string targetWorkspaceDir)
    {
        if (string.IsNullOrWhiteSpace(sourceStorageDir))
            return 0;

        var normStorage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceStorageDir));
        var normTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetWorkspaceDir));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normStorage, normTarget, comparison))
            return 0;

        var srcAssets = Path.Combine(normStorage, "assets");
        if (!Directory.Exists(srcAssets))
            return 0;

        var dstAssets = Path.Combine(normTarget, "assets");
        int count = 0;
        foreach (var srcFile in Directory.EnumerateFiles(srcAssets, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcAssets, srcFile);
            if (!PathConfinement.TryResolveInside(dstAssets, rel, out var dstFile))
                continue;

            var parent = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            File.Copy(srcFile, dstFile, overwrite: true);
            count++;
        }

        return count;
    }

    private static void CopyReferencedAssets(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string>? relativeAssets)
    {
        if (relativeAssets is null || relativeAssets.Count == 0)
            return;

        foreach (var rel in relativeAssets)
        {
            if (PathConfinement.TryResolveInside(sourceBaseDir, rel, out var srcFull) && File.Exists(srcFull) &&
                PathConfinement.TryResolveInside(destDir, rel, out var dstFull))
            {
                if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
                File.Copy(srcFull, dstFull, overwrite: true);
            }
        }
    }
}
