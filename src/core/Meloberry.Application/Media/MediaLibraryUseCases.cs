using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record GetMediaLibraryQuery(
    string? MediaKind = null,
    string? SessionId = null);

public sealed class GetMediaLibraryHandler(IUploadVaultStore uploadVaultStore)
{
    public Task<MediaLibraryOverviewDto> HandleAsync(
        GetMediaLibraryQuery query,
        CancellationToken cancellationToken = default) =>
        uploadVaultStore.GetLibraryOverviewAsync(
            string.IsNullOrWhiteSpace(query.MediaKind) ? null : query.MediaKind.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(query.SessionId) ? null : query.SessionId.Trim(),
            cancellationToken);
}

public sealed record OptimizeMediaImageCommand(
    string? Sha256 = null,
    string? FilePath = null,
    int MaxDimensionPx = 1920,
    int JpegQuality = 85,
    bool ConvertLargePngPhotosToJpeg = false);

public sealed record OptimizeMediaImageResponse(
    string? OldSha256,
    string? NewSha256,
    string OutputFilePath,
    long OriginalBytes,
    long OptimizedBytes,
    long SavedBytes,
    int OriginalWidth,
    int OriginalHeight,
    int OptimizedWidth,
    int OptimizedHeight,
    bool WasModified);

public sealed class OptimizeMediaImageHandler(
    IUploadVaultStore uploadVaultStore,
    IImageProcessor imageProcessor,
    IStoragePathProvider storagePathProvider)
{
    public async Task<Result<OptimizeMediaImageResponse>> HandleAsync(
        OptimizeMediaImageCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!imageProcessor.IsSupported)
        {
            return new Error(
                "Media.ImageProcessingUnavailable",
                "Image optimization is not supported in this host.",
                ErrorType.Failure);
        }

        var options = new ImageOptimizationOptions(
            MaxDimensionPx: Math.Clamp(command.MaxDimensionPx, 256, 8192),
            JpegQuality: Math.Clamp(command.JpegQuality, 40, 100),
            ConvertLargePngPhotosToJpeg: command.ConvertLargePngPhotosToJpeg);

        if (!string.IsNullOrWhiteSpace(command.Sha256))
        {
            var sha = command.Sha256.Trim().ToLowerInvariant();
            var asset = await uploadVaultStore.FindAssetBySha256Async(sha, cancellationToken);
            if (asset is null)
                return new Error("Vault.NotFound", $"Vault asset '{sha}' was not found.", ErrorType.NotFound);

            if (!string.Equals(asset.MediaKind, "image", StringComparison.OrdinalIgnoreCase))
                return new Error("Media.NotAnImage", $"Vault asset '{sha}' is '{asset.MediaKind}', not an image.", ErrorType.Validation);

            var vaultFile = await uploadVaultStore.ResolveVaultFilePathAsync(sha, cancellationToken);
            if (string.IsNullOrWhiteSpace(vaultFile) || !File.Exists(vaultFile))
                return new Error("Vault.MissingFile", $"Physical vault file for '{sha}' is missing.", ErrorType.NotFound);

            var tempDir = Path.Combine(storagePathProvider.UploadsDirectory, $".opt_tmp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string? createdTemp = null;
            try
            {
                var optRes = await imageProcessor.OptimizeImageAsync(vaultFile, tempDir, options, cancellationToken);
                if (!optRes.IsSuccess) return optRes.Error!;
                var opt = optRes.Value;
                if (opt.WasModified && !string.Equals(opt.OutputFilePath, vaultFile, StringComparison.OrdinalIgnoreCase))
                    createdTemp = opt.OutputFilePath;

                if (!opt.WasModified)
                {
                    return new OptimizeMediaImageResponse(
                        OldSha256: sha,
                        NewSha256: sha,
                        OutputFilePath: vaultFile,
                        OriginalBytes: opt.OriginalBytes,
                        OptimizedBytes: opt.OptimizedBytes,
                        SavedBytes: 0,
                        OriginalWidth: opt.OriginalWidth,
                        OriginalHeight: opt.OriginalHeight,
                        OptimizedWidth: opt.OptimizedWidth,
                        OptimizedHeight: opt.OptimizedHeight,
                        WasModified: false);
                }

                var replaceRes = await uploadVaultStore.ReplaceAssetContentAsync(
                    sha,
                    opt.OutputFilePath,
                    opt.OutputExtension,
                    cancellationToken);
                if (!replaceRes.IsSuccess) return replaceRes.Error!;

                var updated = replaceRes.Value;
                var newPath = await uploadVaultStore.ResolveVaultFilePathAsync(updated.Sha256, cancellationToken) ?? vaultFile;
                return new OptimizeMediaImageResponse(
                    OldSha256: sha,
                    NewSha256: updated.Sha256,
                    OutputFilePath: newPath,
                    OriginalBytes: opt.OriginalBytes,
                    OptimizedBytes: opt.OptimizedBytes,
                    SavedBytes: opt.SavedBytes,
                    OriginalWidth: opt.OriginalWidth,
                    OriginalHeight: opt.OriginalHeight,
                    OptimizedWidth: opt.OptimizedWidth,
                    OptimizedHeight: opt.OptimizedHeight,
                    WasModified: true);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(createdTemp) && File.Exists(createdTemp))
                {
                    try { File.Delete(createdTemp); } catch { }
                }
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        if (!string.IsNullOrWhiteSpace(command.FilePath))
        {
            var fullSource = Path.GetFullPath(command.FilePath.Trim());
            if (!File.Exists(fullSource))
                return new Error("File.NotFound", $"Image file '{command.FilePath}' was not found.", ErrorType.NotFound);

            var tempDir = Path.Combine(Path.GetTempPath(), $"mby_opt_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var optRes = await imageProcessor.OptimizeImageAsync(fullSource, tempDir, options, cancellationToken);
                if (!optRes.IsSuccess) return optRes.Error!;
                var opt = optRes.Value;

                if (opt.WasModified && File.Exists(opt.OutputFilePath))
                {
                    var targetPath = string.Equals(Path.GetExtension(fullSource), opt.OutputExtension, StringComparison.OrdinalIgnoreCase)
                        ? fullSource
                        : Path.ChangeExtension(fullSource, opt.OutputExtension);
                    File.Copy(opt.OutputFilePath, targetPath, overwrite: true);
                    if (!string.Equals(targetPath, fullSource, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(fullSource); } catch { }
                    }

                    return new OptimizeMediaImageResponse(
                        OldSha256: null,
                        NewSha256: null,
                        OutputFilePath: targetPath,
                        OriginalBytes: opt.OriginalBytes,
                        OptimizedBytes: opt.OptimizedBytes,
                        SavedBytes: opt.SavedBytes,
                        OriginalWidth: opt.OriginalWidth,
                        OriginalHeight: opt.OriginalHeight,
                        OptimizedWidth: opt.OptimizedWidth,
                        OptimizedHeight: opt.OptimizedHeight,
                        WasModified: true);
                }

                return new OptimizeMediaImageResponse(
                    OldSha256: null,
                    NewSha256: null,
                    OutputFilePath: fullSource,
                    OriginalBytes: opt.OriginalBytes,
                    OptimizedBytes: opt.OptimizedBytes,
                    SavedBytes: 0,
                    OriginalWidth: opt.OriginalWidth,
                    OriginalHeight: opt.OriginalHeight,
                    OptimizedWidth: opt.OptimizedWidth,
                    OptimizedHeight: opt.OptimizedHeight,
                    WasModified: false);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        return new Error("Media.InvalidArgs", "Provide either 'sha256' or 'filePath' to optimize an image.", ErrorType.Validation);
    }
}

public sealed record GetAssetThumbnailQuery(
    string? Sha256 = null,
    string? FilePath = null,
    int MaxDimensionPx = 320);

public sealed class GetAssetThumbnailHandler(
    IUploadVaultStore uploadVaultStore,
    IImageProcessor imageProcessor)
{
    public async Task<Result<ThumbnailResult>> HandleAsync(
        GetAssetThumbnailQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        int maxDim = Math.Clamp(query.MaxDimensionPx, 64, 1024);
        string? sourcePath = null;
        string cacheKey;

        if (!string.IsNullOrWhiteSpace(query.Sha256))
        {
            var sha = query.Sha256.Trim().ToLowerInvariant();
            sourcePath = await uploadVaultStore.ResolveVaultFilePathAsync(sha, cancellationToken);
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return new Error("Vault.NotFound", $"Vault asset '{sha}' was not found.", ErrorType.NotFound);
            cacheKey = sha;
        }
        else if (!string.IsNullOrWhiteSpace(query.FilePath))
        {
            var full = Path.GetFullPath(query.FilePath.Trim());
            if (!File.Exists(full))
                return new Error("File.NotFound", $"File '{query.FilePath}' was not found.", ErrorType.NotFound);
            sourcePath = full;
            var info = new FileInfo(full);
            cacheKey = $"{full.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        else
        {
            return new Error("Media.InvalidArgs", "Provide either 'sha256' or 'filePath'.", ErrorType.Validation);
        }

        return await imageProcessor.GetOrCreateThumbnailAsync(sourcePath, cacheKey, maxDim, cancellationToken);
    }
}
