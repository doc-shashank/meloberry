using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

/// <summary>
/// Stages and verifies confined image files for a workspace session while optionally
/// deduplicating them inside the shared <see cref="IUploadVaultStore"/>.
/// </summary>
internal static class WorkspaceAssetStaging
{
    public static async Task<Result<string?>> CopyConfinedImageAsync(
        string? rawPath,
        string componentBaseDirectory,
        string storageDirectory,
        IContentInspector contentInspector,
        CancellationToken cancellationToken,
        string? specRootDirectory = null,
        IUploadVaultStore? uploadVaultStore = null,
        string? sessionId = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return (string?)null;

        var normalizedForward = rawPath.Trim().Replace('\\', '/');
        if (normalizedForward.StartsWith("./", StringComparison.Ordinal))
            normalizedForward = normalizedForward[2..];

        if (normalizedForward.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
        {
            var assetsRoot = Path.Combine(storageDirectory, "assets");
            var relativeUnderAssets = normalizedForward["assets/".Length..];
            if (!PathConfinement.TryResolveInside(assetsRoot, relativeUnderAssets, out var storedFullPath))
                return new Error("Asset.InvalidPath", $"JSON imagePath '{rawPath}' must stay inside the workspace assets directory.", ErrorType.Validation);

            if (File.Exists(storedFullPath))
            {
                var relAssetPath = $"assets/{Path.GetRelativePath(assetsRoot, storedFullPath).Replace('\\', '/')}";
                var verifyRes = await contentInspector.VerifyStoredAssetAsync(storageDirectory, relAssetPath, cancellationToken);
                if (!verifyRes.IsSuccess) return verifyRes.Error!;
                if (uploadVaultStore is not null && !string.IsNullOrWhiteSpace(sessionId))
                    _ = await uploadVaultStore.IngestFileAsync(storedFullPath, sessionId, role: "asset", cancellationToken: cancellationToken);
                return relAssetPath;
            }
        }

        if (!ConfinedFileResolver.TryResolveConfinedInputFile(rawPath, componentBaseDirectory, specRootDirectory, out var resolvedPath))
            return new Error("Asset.InvalidPath", $"JSON imagePath '{rawPath}' must be relative and stay inside the input directory.", ErrorType.Validation);

        if (!File.Exists(resolvedPath))
            return new Error("Asset.NotFound", $"Referenced asset '{rawPath}' was not found.", ErrorType.NotFound);

        if (uploadVaultStore is not null && !string.IsNullOrWhiteSpace(sessionId))
        {
            var vaultRes = await uploadVaultStore.IngestFileAsync(resolvedPath, sessionId, role: "asset", cancellationToken: cancellationToken);
            if (!vaultRes.IsSuccess) return vaultRes.Error!;

            if (string.Equals(vaultRes.Value.MediaKind, "image", StringComparison.OrdinalIgnoreCase))
            {
                var fastCopy = await contentInspector.CopyVerifiedVaultImageAsync(
                    vaultRes.Value.VaultFilePath,
                    Path.GetFileName(resolvedPath),
                    vaultRes.Value.Sha256,
                    storageDirectory,
                    cancellationToken);
                return fastCopy.IsSuccess ? fastCopy.Value.RelativeAssetPath : fastCopy.Error!;
            }
        }

        var copyRes = await contentInspector.CopyAndVerifyImageAsync(resolvedPath, storageDirectory, cancellationToken);
        return copyRes.IsSuccess ? copyRes.Value : copyRes.Error!;
    }

    /// <summary>
    /// Stages any relative <c>assets/...</c> images referenced inside Markdown prose so they remain
    /// intact at their exact relative path under <paramref name="storageDirectory"/> when finalizing
    /// from an external workbench directory, while enforcing strict path confinement and image verification.
    /// </summary>
    public static async Task<Result> StageMarkdownReferencedAssetsAsync(
        IEnumerable<string> relativeAssetPaths,
        string componentBaseDirectory,
        string storageDirectory,
        IContentInspector contentInspector,
        CancellationToken cancellationToken,
        string? specRootDirectory = null,
        IUploadVaultStore? uploadVaultStore = null,
        string? sessionId = null)
    {
        foreach (var rawPath in relativeAssetPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var norm = PathConfinement.NormalizeRelativeAssetPath(rawPath);
            if (string.IsNullOrWhiteSpace(norm) || !norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                continue;

            var relUnderAssets = norm["assets/".Length..];
            var dstAssetsRoot = Path.Combine(storageDirectory, "assets");
            if (!PathConfinement.TryResolveInside(dstAssetsRoot, relUnderAssets, out var dstFullPath))
                return new Error("Asset.InvalidPath", $"Markdown image path '{rawPath}' escapes the workspace assets directory.", ErrorType.Validation);

            if (File.Exists(dstFullPath))
            {
                var verifyStored = await contentInspector.VerifyStoredAssetAsync(storageDirectory, norm, cancellationToken);
                if (!verifyStored.IsSuccess) return verifyStored.Error!;
                continue;
            }

            if (!ConfinedFileResolver.TryResolveConfinedInputFile(norm, componentBaseDirectory, specRootDirectory, out var srcFullPath))
                return new Error("Asset.InvalidPath", $"Markdown image path '{rawPath}' must stay confined inside the workspace directory.", ErrorType.Validation);

            if (!File.Exists(srcFullPath))
                return new Error("Asset.NotFound", $"Markdown-referenced asset '{rawPath}' was not found.", ErrorType.NotFound);

            var srcRoot = PathConfinement.TryResolveInside(componentBaseDirectory, norm, out _)
                ? componentBaseDirectory
                : (specRootDirectory ?? componentBaseDirectory);
            var verifySrc = await contentInspector.VerifyStoredAssetAsync(srcRoot, norm, cancellationToken);
            if (!verifySrc.IsSuccess) return verifySrc.Error!;

            var dstParent = Path.GetDirectoryName(dstFullPath);
            if (!string.IsNullOrWhiteSpace(dstParent))
                Directory.CreateDirectory(dstParent);
            File.Copy(srcFullPath, dstFullPath, overwrite: true);

            if (uploadVaultStore is not null && !string.IsNullOrWhiteSpace(sessionId))
                _ = await uploadVaultStore.IngestFileAsync(dstFullPath, sessionId, role: "asset", cancellationToken: cancellationToken);
        }

        return Result.Success();
    }
}
