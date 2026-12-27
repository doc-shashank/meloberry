using System.Security.Cryptography;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using SkiaSharp;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Cross-platform SkiaSharp raster image processor providing header dimension probing,
/// persistent SHA-256 cached thumbnail generation (<c>{Uploads}/.thumbs/</c>), and web-ready
/// image downscaling / compression (PNG, JPEG, WebP).
/// </summary>
public sealed class NativeImageProcessor(MeloberryStorageOptions storageOptions) : IImageProcessor
{
    private static readonly SKSamplingOptions HighQualitySampling = new(SKCubicResampler.Mitchell);

    public bool IsSupported => true;

    public Task<Result<ImageDimensions>> ProbeDimensionsAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Task.FromResult(Result<ImageDimensions>.Failure(
                new Error("File.NotFound", $"Image '{filePath}' was not found.", ErrorType.NotFound)));

        if (MediaFileProbe.TryProbeRasterDimensions(filePath, out int w, out int h))
            return Task.FromResult(Result<ImageDimensions>.Success(new ImageDimensions(w, h)));

        try
        {
            using var codec = SKCodec.Create(filePath);
            if (codec is not null && codec.Info.Width > 0 && codec.Info.Height > 0)
                return Task.FromResult(Result<ImageDimensions>.Success(new ImageDimensions(codec.Info.Width, codec.Info.Height)));
        }
        catch
        {
            // Fall through to validation error
        }

        return Task.FromResult(Result<ImageDimensions>.Failure(
            new Error("Media.ProbeFailed", $"Could not read pixel dimensions for '{filePath}'.", ErrorType.Validation)));
    }

    public async Task<Result<ThumbnailResult>> GetOrCreateThumbnailAsync(
        string sourceFilePath,
        string cacheKey,
        int maxDimensionPx = 320,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new Error("File.NotFound", $"Image '{sourceFilePath}' was not found.", ErrorType.NotFound);

        var fullSource = Path.GetFullPath(sourceFilePath);
        var ext = Path.GetExtension(fullSource).ToLowerInvariant();
        int targetMax = Math.Clamp(maxDimensionPx, 48, 1024);

        // SVG is vector and renders crisply at any size in WebView2; return directly.
        if (ext == ".svg")
            return new ThumbnailResult(fullSource, targetMax, targetMax, FromCache: true);

        // Compute stable 64-char hex key for thumbnail cache files so Vault orphan pruning can match them
        string fileKey = !string.IsNullOrWhiteSpace(cacheKey)
            ? NormalizeCacheKey(cacheKey)
            : await ResolveContentKeyAsync(fullSource, cancellationToken);
        var thumbsDir = Path.Combine(storageOptions.UploadsDirectory, ".thumbs");
        Directory.CreateDirectory(thumbsDir);

        var thumbPng = Path.Combine(thumbsDir, $"{fileKey}_{targetMax}.png");
        var thumbJpg = Path.Combine(thumbsDir, $"{fileKey}_{targetMax}.jpg");
        if (File.Exists(thumbJpg) && MediaFileProbe.TryProbeRasterDimensions(thumbJpg, out int cwJ, out int chJ))
            return new ThumbnailResult(thumbJpg, cwJ, chJ, FromCache: true);
        if (File.Exists(thumbPng) && MediaFileProbe.TryProbeRasterDimensions(thumbPng, out int cwP, out int chP))
            return new ThumbnailResult(thumbPng, cwP, chP, FromCache: true);

        // If source image is already small enough, return it directly without creating a redundant cache file
        if (MediaFileProbe.TryProbeRasterDimensions(fullSource, out int origW, out int origH) &&
            origW <= targetMax && origH <= targetMax)
        {
            return new ThumbnailResult(fullSource, origW, origH, FromCache: true);
        }

        return await Task.Run<Result<ThumbnailResult>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var srcBmp = TryDecodeBitmap(fullSource);
            if (srcBmp is null || srcBmp.Width <= 0 || srcBmp.Height <= 0)
            {
                return new ThumbnailResult(
                    fullSource,
                    origW > 0 ? origW : targetMax,
                    origH > 0 ? origH : targetMax,
                    FromCache: false);
            }

            var (tw, th) = ComputeFitDimensions(srcBmp.Width, srcBmp.Height, targetMax);
            bool hasAlpha = HasMeaningfulAlpha(srcBmp);
            string destPath = hasAlpha ? thumbPng : thumbJpg;
            string tmpPath = Path.Combine(thumbsDir, $".tmp_{Guid.NewGuid():N}{(hasAlpha ? ".png" : ".jpg")}");

            try
            {
                var format = hasAlpha ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
                var saveErr = RenderResizedToFile(srcBmp, tw, th, tmpPath, format, quality: 82, preserveAlpha: hasAlpha);
                if (saveErr is not null)
                    return saveErr;

                try
                {
                    File.Move(tmpPath, destPath, overwrite: true);
                }
                catch (IOException) when (File.Exists(destPath))
                {
                    TryDeleteFile(tmpPath);
                }

                return new ThumbnailResult(destPath, tw, th, FromCache: false);
            }
            finally
            {
                TryDeleteFile(tmpPath);
            }
        }, cancellationToken);
    }

    public async Task<Result<ImageOptimizationResult>> OptimizeImageAsync(
        string sourceFilePath,
        string destinationDirectory,
        ImageOptimizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new Error("File.NotFound", $"Image '{sourceFilePath}' was not found.", ErrorType.NotFound);

        var opts = options ?? new ImageOptimizationOptions();
        var fullSource = Path.GetFullPath(sourceFilePath);
        var fullDestDir = Path.GetFullPath(destinationDirectory);
        var origBytes = new FileInfo(fullSource).Length;
        if (origBytes == 0)
            return new Error("Media.InvalidImage", $"Image '{fullSource}' is empty.", ErrorType.Validation);

        var srcExt = Path.GetExtension(fullSource).ToLowerInvariant();

        if (srcExt == ".svg")
        {
            return new ImageOptimizationResult(
                OutputFilePath: fullSource,
                OutputExtension: ".svg",
                OriginalBytes: origBytes,
                OptimizedBytes: origBytes,
                OriginalWidth: 0,
                OriginalHeight: 0,
                OptimizedWidth: 0,
                OptimizedHeight: 0,
                WasModified: false);
        }

        return await Task.Run<Result<ImageOptimizationResult>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var srcBmp = TryDecodeBitmap(fullSource);
            if (srcBmp is null || srcBmp.Width <= 0 || srcBmp.Height <= 0)
            {
                return new Error(
                    "Media.InvalidImage",
                    $"File '{fullSource}' is not a valid decodable raster image.",
                    ErrorType.Validation);
            }

            int origW = srcBmp.Width;
            int origH = srcBmp.Height;
            int maxDim = Math.Clamp(opts.MaxDimensionPx, 256, 8192);
            int quality = Math.Clamp(opts.JpegQuality, 40, 100);
            var (targetW, targetH) = ComputeFitDimensions(origW, origH, maxDim);
            bool needsResize = targetW < origW || targetH < origH;

            bool isBmp = srcExt == ".bmp";
            bool isPng = srcExt == ".png";
            bool isJpg = srcExt is ".jpg" or ".jpeg";
            bool isWebp = srcExt == ".webp";
            bool hasAlpha = HasMeaningfulAlpha(srcBmp);
            bool convertToJpeg = isJpg ||
                (opts.ConvertLargePngPhotosToJpeg && (isPng || isBmp) && !hasAlpha);

            string desiredExt = convertToJpeg
                ? ".jpg"
                : (isWebp ? ".webp" : (isBmp ? ".png" : srcExt));
            if (desiredExt is not (".jpg" or ".png" or ".webp"))
                desiredExt = ".png";

            if (!needsResize && !isBmp && !convertToJpeg && (isPng || isWebp))
            {
                return new ImageOptimizationResult(
                    OutputFilePath: fullSource,
                    OutputExtension: srcExt,
                    OriginalBytes: origBytes,
                    OptimizedBytes: origBytes,
                    OriginalWidth: origW,
                    OriginalHeight: origH,
                    OptimizedWidth: origW,
                    OptimizedHeight: origH,
                    WasModified: false);
            }

            Directory.CreateDirectory(fullDestDir);
            string actualDest = Path.Combine(fullDestDir, $"opt_{Guid.NewGuid():N}{desiredExt}");

            var targetFormat = desiredExt switch
            {
                ".jpg" => SKEncodedImageFormat.Jpeg,
                ".webp" => SKEncodedImageFormat.Webp,
                _ => SKEncodedImageFormat.Png
            };

            var saveErr = RenderResizedToFile(srcBmp, targetW, targetH, actualDest, targetFormat, quality, preserveAlpha: hasAlpha);
            if (saveErr is not null)
                return saveErr;

            long newBytes = new FileInfo(actualDest).Length;
            bool formatConverted = !string.Equals(desiredExt, srcExt, StringComparison.OrdinalIgnoreCase);
            if (!formatConverted && newBytes >= origBytes)
            {
                TryDeleteFile(actualDest);
                return new ImageOptimizationResult(
                    OutputFilePath: fullSource,
                    OutputExtension: srcExt,
                    OriginalBytes: origBytes,
                    OptimizedBytes: origBytes,
                    OriginalWidth: origW,
                    OriginalHeight: origH,
                    OptimizedWidth: origW,
                    OptimizedHeight: origH,
                    WasModified: false);
            }

            return new ImageOptimizationResult(
                OutputFilePath: actualDest,
                OutputExtension: desiredExt,
                OriginalBytes: origBytes,
                OptimizedBytes: newBytes,
                OriginalWidth: origW,
                OriginalHeight: origH,
                OptimizedWidth: targetW,
                OptimizedHeight: targetH,
                WasModified: true);
        }, cancellationToken);
    }

    private static string NormalizeCacheKey(string rawKey)
    {
        var trimmed = rawKey.Trim();
        if (trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit))
            return trimmed.ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(trimmed)));
    }

    public static (int Width, int Height) ComputeFitDimensions(int width, int height, int maxDimensionPx)
    {
        if (width <= 0 || height <= 0)
            return (Math.Max(1, width), Math.Max(1, height));

        int longest = Math.Max(width, height);
        if (longest <= maxDimensionPx)
            return (width, height);

        double scale = (double)maxDimensionPx / longest;
        int w = Math.Max(1, (int)Math.Round(width * scale));
        int h = Math.Max(1, (int)Math.Round(height * scale));
        return (w, h);
    }

    private static async Task<string> ResolveContentKeyAsync(string fullPath, CancellationToken ct)
    {
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        if (stem.Length == 64 && stem.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
            return stem.ToLowerInvariant();

        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexStringLower(hash);
    }

    private static SKBitmap? TryDecodeBitmap(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SKBitmap.Decode(fs);
        }
        catch
        {
            return null;
        }
    }

    private static bool HasMeaningfulAlpha(SKBitmap srcBmp)
    {
        if (srcBmp.AlphaType == SKAlphaType.Opaque)
            return false;

        int width = srcBmp.Width;
        int height = srcBmp.Height;
        int stepX = Math.Max(1, width / 16);
        int stepY = Math.Max(1, height / 16);
        for (int y = 0; y < height; y += stepY)
        {
            for (int x = 0; x < width; x += stepX)
            {
                if (srcBmp.GetPixel(x, y).Alpha < 250)
                    return true;
            }
        }
        return false;
    }

    private static Error? RenderResizedToFile(
        SKBitmap srcBmp,
        int targetW,
        int targetH,
        string destPath,
        SKEncodedImageFormat format,
        int quality,
        bool preserveAlpha)
    {
        bool opaqueOutput = format == SKEncodedImageFormat.Jpeg || !preserveAlpha;
        var destInfo = new SKImageInfo(
            targetW,
            targetH,
            SKColorType.Rgba8888,
            opaqueOutput ? SKAlphaType.Opaque : SKAlphaType.Premul);

        using var destBmp = new SKBitmap(destInfo);
        using (var canvas = new SKCanvas(destBmp))
        {
            if (opaqueOutput)
                canvas.Clear(SKColors.White);
            else
                canvas.Clear(SKColors.Transparent);

            using var srcImg = SKImage.FromBitmap(srcBmp);
            var destRect = new SKRect(0, 0, targetW, targetH);
            canvas.DrawImage(srcImg, destRect, HighQualitySampling);
        }

        using var outImg = SKImage.FromBitmap(destBmp);
        using var encoded = outImg.Encode(format, Math.Clamp(quality, 1, 100));
        if (encoded is null)
            return new Error("Media.EncodeFailed", $"SkiaSharp failed to encode {format} image.", ErrorType.Failure);

        using var outStream = File.Open(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoded.SaveTo(outStream);
        return null;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }
}
