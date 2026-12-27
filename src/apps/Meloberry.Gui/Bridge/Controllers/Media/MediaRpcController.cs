using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class MediaRpcController(
    GetMediaLibraryHandler mediaLibraryHandler,
    GetAssetThumbnailHandler thumbnailHandler,
    OptimizeMediaImageHandler optimizeImageHandler,
    CleanupUploadVaultHandler cleanupVaultHandler,
    IUploadVaultStore uploadVaultStore,
    ScanUnusedSessionAssetsHandler scanUnusedAssetsHandler,
    PruneUnusedSessionAssetsHandler pruneUnusedAssetsHandler,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IAssetPreviewHost? assetPreviewHost = null,
    IStoragePathProvider? storagePathProvider = null,
    AssetPathConfinement? assetPathConfinement = null) : IRpcController
{
    private const long MaxReadableTextBytes = 2L * 1024 * 1024;
    private static readonly HashSet<string> AllowedTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".md", ".markdown", ".txt", ".svg"
    };

    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "media.library.get",
        "media.library.upload",
        "media.asset.thumbnail",
        "media.asset.optimize",
        "media.asset.delete",
        "media.vault.cleanup",
        "media.session.assets.scan",
        "media.session.assets.prune",
        "media.file.readText"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "media.library.get":
            {
                var kind = RpcParams.GetString(parameters, "mediaKind");
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                int thumbSize = Math.Clamp(RpcParams.GetNullableInt(parameters, "thumbnailSizePx") ?? 240, 64, 512);
                bool includeThumbnails = RpcParams.GetBool(parameters, "includeThumbnails", defaultValue: true);

                var overview = await mediaLibraryHandler.HandleAsync(new GetMediaLibraryQuery(kind, sessionId), cancellationToken);
                var assetsWithUrls = new List<object>(overview.Assets.Count);

                foreach (var asset in overview.Assets)
                {
                    string? previewUrl = null;
                    string? fullUrl = asset.FileExistsOnDisk ? assetPreviewHost?.BuildAssetUrl(asset.VaultFilePath) : null;

                    if (includeThumbnails &&
                        asset.FileExistsOnDisk &&
                        string.Equals(asset.MediaKind, "image", StringComparison.OrdinalIgnoreCase))
                    {
                        var thumbRes = await thumbnailHandler.HandleAsync(
                            new GetAssetThumbnailQuery(Sha256: asset.Sha256, MaxDimensionPx: thumbSize),
                            cancellationToken);
                        if (thumbRes.IsSuccess)
                            previewUrl = assetPreviewHost?.BuildAssetUrl(thumbRes.Value.ThumbnailFilePath);
                    }

                    previewUrl ??= fullUrl;

                    assetsWithUrls.Add(new
                    {
                        sha256 = asset.Sha256,
                        extension = asset.Extension,
                        mediaKind = asset.MediaKind,
                        byteLength = asset.ByteLength,
                        createdAtUtc = asset.CreatedAtUtc,
                        vaultFilePath = asset.VaultFilePath,
                        fileExistsOnDisk = asset.FileExistsOnDisk,
                        pixelWidth = asset.PixelWidth,
                        pixelHeight = asset.PixelHeight,
                        pdfCacheKey = asset.PdfCacheKey,
                        referenceCount = asset.ReferenceCount,
                        isStandalone = asset.IsStandalone,
                        sessions = asset.Sessions,
                        thumbnailUrl = previewUrl,
                        fullUrl
                    });
                }

                var vaultDir = storagePathProvider?.UploadsDirectory;
                if (!string.IsNullOrWhiteSpace(vaultDir))
                    Directory.CreateDirectory(vaultDir);

                return Result<object?>.Success(new
                {
                    uniqueAssetCount = overview.UniqueAssetCount,
                    totalLinkCount = overview.TotalReferenceCount,
                    orphanAssetCount = overview.OrphanedAssetCount,
                    storedBytes = overview.UniqueBytes,
                    logicalBytes = overview.LogicalReferencedBytes,
                    savedBytes = overview.SavedBytes,
                    vaultDirectory = vaultDir,
                    assets = assetsWithUrls
                });
            }

            case "media.library.upload":
            {
                var singlePath = RpcParams.GetString(parameters, "filePath") ?? RpcParams.GetString(parameters, "sourceFilePath");
                var listPaths = RpcParams.GetStringList(parameters, "filePaths");
                var targets = new List<string>();
                if (!string.IsNullOrWhiteSpace(singlePath))
                    targets.Add(singlePath.Trim());
                if (listPaths is { Count: > 0 })
                {
                    foreach (var p in listPaths)
                    {
                        if (!string.IsNullOrWhiteSpace(p))
                            targets.Add(p.Trim());
                    }
                }

                if (targets.Count == 0)
                    return RpcParams.MissingParam("filePath");

                var uploaded = new List<VaultIngestResult>();
                var errors = new List<string>();
                foreach (var target in targets)
                {
                    var ingestRes = await uploadVaultStore.IngestFileAsync(
                        sourceFilePath: target,
                        sessionId: null,
                        role: "library",
                        isStandalone: true,
                        cancellationToken: cancellationToken);
                    if (ingestRes.IsSuccess)
                        uploaded.Add(ingestRes.Value);
                    else
                        errors.Add($"{Path.GetFileName(target)}: {ingestRes.Error!.Description}");
                }

                if (uploaded.Count == 0 && errors.Count > 0)
                    return new Error("Media.UploadFailed", errors[0], ErrorType.Validation);

                return Result<object?>.Success(new
                {
                    uploadedCount = uploaded.Count,
                    uploads = uploaded,
                    errors
                });
            }

            case "media.asset.thumbnail":
            {
                var sha = RpcParams.GetString(parameters, "sha256");
                var filePath = RpcParams.GetString(parameters, "filePath");
                int maxSize = RpcParams.GetNullableInt(parameters, "maxSizePx")
                    ?? RpcParams.GetNullableInt(parameters, "maxDimensionPx")
                    ?? 320;

                var res = await thumbnailHandler.HandleAsync(
                    new GetAssetThumbnailQuery(Sha256: sha, FilePath: filePath, MaxDimensionPx: maxSize),
                    cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var url = assetPreviewHost?.BuildAssetUrl(res.Value.ThumbnailFilePath);
                return Result<object?>.Success(new
                {
                    thumbnailPath = res.Value.ThumbnailFilePath,
                    url,
                    width = res.Value.Width,
                    height = res.Value.Height,
                    fromCache = res.Value.FromCache
                });
            }

            case "media.asset.optimize":
            {
                var cmd = new OptimizeMediaImageCommand(
                    Sha256: RpcParams.GetString(parameters, "sha256"),
                    FilePath: RpcParams.GetString(parameters, "filePath"),
                    MaxDimensionPx: RpcParams.GetNullableInt(parameters, "maxDimensionPx") ?? 1920,
                    JpegQuality: RpcParams.GetNullableInt(parameters, "jpegQuality") ?? 85,
                    ConvertLargePngPhotosToJpeg: RpcParams.GetBool(parameters, "convertOpaquePngToJpeg") ||
                                                 RpcParams.GetBool(parameters, "convertLargePngPhotosToJpeg"));
                var res = await optimizeImageHandler.HandleAsync(cmd, cancellationToken);
                if (!res.IsSuccess) return res.Error!;
                var v = res.Value;
                return Result<object?>.Success(new
                {
                    originalSha256 = v.OldSha256,
                    updatedSha256 = v.NewSha256,
                    targetPath = v.OutputFilePath,
                    originalWidth = v.OriginalWidth,
                    originalHeight = v.OriginalHeight,
                    optimizedWidth = v.OptimizedWidth,
                    optimizedHeight = v.OptimizedHeight,
                    originalBytes = v.OriginalBytes,
                    optimizedBytes = v.OptimizedBytes,
                    savedBytes = v.SavedBytes,
                    modified = v.WasModified,
                    message = v.WasModified
                        ? $"Optimized to {v.OptimizedWidth}x{v.OptimizedHeight} (saved {v.SavedBytes} bytes)."
                        : "Image is already optimal."
                });
            }

            case "media.asset.delete":
            {
                var sha = RpcParams.GetString(parameters, "sha256");
                if (string.IsNullOrWhiteSpace(sha)) return RpcParams.MissingParam("sha256");

                var res = await uploadVaultStore.DeleteAssetAsync(sha.Trim(), cancellationToken);
                return RpcParams.Box(res);
            }

            case "media.vault.cleanup":
            {
                var res = await cleanupVaultHandler.HandleAsync(cancellationToken);
                return Result<object?>.Success(res);
            }

            case "media.session.assets.scan":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                var wsDir = RpcParams.GetString(parameters, "workspaceDirectory")
                    ?? (string.IsNullOrWhiteSpace(sessionId) ? activeWorkspaceDirectory.ActiveDirectory : null);

                var res = await scanUnusedAssetsHandler.HandleAsync(
                    new ScanUnusedSessionAssetsCommand(sessionId, wsDir),
                    cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var report = res.Value;
                var unusedWithUrls = report.UnusedAssets.Select(u => new
                {
                    relativePath = u.RelativePath,
                    fullPath = u.FullPath,
                    byteLength = u.ByteLength,
                    lastWriteTimeUtc = u.LastWriteTimeUtc,
                    companionPaths = u.CompanionPaths,
                    previewUrl = assetPreviewHost?.BuildAssetUrl(u.FullPath)
                }).ToList();

                return Result<object?>.Success(new
                {
                    sessionId = report.SessionId,
                    storageDirectory = report.StorageDirectory,
                    totalAssetFileCount = report.TotalAssetFileCount,
                    referencedAssetCount = report.ReferencedAssetCount,
                    unusedAssetCount = report.UnusedAssetCount,
                    totalAssetBytes = report.TotalAssetBytes,
                    unusedAssetBytes = report.UnusedAssetBytes,
                    unusedAssets = unusedWithUrls
                });
            }

            case "media.session.assets.prune":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                var wsDir = RpcParams.GetString(parameters, "workspaceDirectory")
                    ?? (string.IsNullOrWhiteSpace(sessionId) ? activeWorkspaceDirectory.ActiveDirectory : null);

                var res = await pruneUnusedAssetsHandler.HandleAsync(
                    new PruneUnusedSessionAssetsCommand(
                        SessionId: sessionId,
                        WorkspaceDirectory: wsDir,
                        RelativePaths: RpcParams.GetStringList(parameters, "relativePaths"),
                        PruneVaultOrphans: RpcParams.GetBool(parameters, "pruneVaultOrphans", defaultValue: true),
                        Source: "gui"),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "media.file.readtext":
            {
                var rawPath = RpcParams.GetString(parameters, "filePath");
                if (string.IsNullOrWhiteSpace(rawPath)) return RpcParams.MissingParam("filePath");

                string fullPath;
                if (assetPathConfinement is not null)
                {
                    var confined = await assetPathConfinement.ValidatePathAsync(
                        rawPath,
                        allowDirectory: false,
                        allowTempPreview: false,
                        cancellationToken: cancellationToken);
                    if (!confined.IsSuccess) return confined.Error!;
                    fullPath = confined.Value;
                }
                else
                {
                    if (rawPath.Contains('\0'))
                        return new Error("Security.InvalidPath", "Path cannot contain null characters.", ErrorType.Validation);
                    try
                    {
                        fullPath = Path.GetFullPath(rawPath.Trim());
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return new Error("Security.InvalidPath", $"Path '{rawPath}' is not a valid filesystem path.", ErrorType.Validation);
                    }
                }

                var ext = Path.GetExtension(fullPath);
                if (!AllowedTextExtensions.Contains(ext))
                    return new Error("Media.UnsupportedTextFile", $"Reading '{ext}' files via media.file.readText is not allowed.", ErrorType.Validation);

                if (!File.Exists(fullPath))
                    return new Error("File.NotFound", $"File '{rawPath}' was not found.", ErrorType.NotFound);

                var info = new FileInfo(fullPath);
                if (info.Length > MaxReadableTextBytes)
                    return new Error("File.TooLarge", $"File '{Path.GetFileName(fullPath)}' exceeds the 2 MB text preview limit.", ErrorType.Validation);

                var content = await File.ReadAllTextAsync(fullPath, cancellationToken);
                return Result<object?>.Success(new { filePath = fullPath, content, byteLength = info.Length });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported media method '{method}'.", ErrorType.NotFound);
        }
    }
}
