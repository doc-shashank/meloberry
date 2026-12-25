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
                    _ = await uploadVaultStore.IngestFileAsync(storedFullPath, sessionId, role: "asset", cancellationToken);
                return relAssetPath;
            }
        }

        if (!ConfinedFileResolver.TryResolveConfinedInputFile(rawPath, componentBaseDirectory, specRootDirectory, out var resolvedPath))
            return new Error("Asset.InvalidPath", $"JSON imagePath '{rawPath}' must be relative and stay inside the input directory.", ErrorType.Validation);

        if (!File.Exists(resolvedPath))
            return new Error("Asset.NotFound", $"Referenced asset '{rawPath}' was not found.", ErrorType.NotFound);

        if (uploadVaultStore is not null && !string.IsNullOrWhiteSpace(sessionId))
        {
            var vaultRes = await uploadVaultStore.IngestFileAsync(resolvedPath, sessionId, role: "asset", cancellationToken);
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
}
