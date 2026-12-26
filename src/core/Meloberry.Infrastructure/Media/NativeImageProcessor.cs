using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Zero-NuGet native Windows GDI+ raster image processor providing header dimension probing,
/// persistent SHA-256 cached thumbnail generation (<c>{Uploads}/.thumbs/</c>), and web-ready
/// image downscaling / JPEG compression.
/// </summary>
public sealed class NativeImageProcessor(MeloberryStorageOptions storageOptions) : IImageProcessor
{
    private const int PixelFormatAlphaFlag = 0x00040000;
    private const int PixelFormat24bppRgb = 0x00021808;
    private const int PixelFormat32bppArgb = 0x0026200A;
    private const int InterpolationModeHighQualityBicubic = 7;
    private const int SmoothingModeHighQuality = 4;
    private const int PixelOffsetModeHighQuality = 4;
    private const int CompositingQualityHighQuality = 2;
    private const int EncoderParameterValueTypeLong = 4;

    private static readonly Guid PngEncoderClsid = new("557CF406-1A04-11D3-9A73-0000F81EF32E");
    private static readonly Guid JpegEncoderClsid = new("557CF401-1A04-11D3-9A73-0000F81EF32E");
    private static readonly Guid EncoderQualityGuid = new("1D5BE4B5-FA4A-452D-9CDD-5DB35105E7EB");

    private static readonly Lock InitLock = new();
    private static bool _gdiInitialized;
    private static bool _gdiAvailable;
    private static nint _gdiToken;

    public bool IsSupported => OperatingSystem.IsWindows() && EnsureGdiPlusInitialized();

    public Task<Result<ImageDimensions>> ProbeDimensionsAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Task.FromResult(Result<ImageDimensions>.Failure(
                new Error("File.NotFound", $"Image '{filePath}' was not found.", ErrorType.NotFound)));

        if (MediaFileProbe.TryProbeRasterDimensions(filePath, out int w, out int h))
            return Task.FromResult(Result<ImageDimensions>.Success(new ImageDimensions(w, h)));

        if (IsSupported && TryLoadGdiImage(filePath, out nint img))
        {
            try
            {
                if (GdipGetImageWidth(img, out uint gw) == 0 && GdipGetImageHeight(img, out uint gh) == 0 && gw > 0 && gh > 0)
                    return Task.FromResult(Result<ImageDimensions>.Success(new ImageDimensions((int)gw, (int)gh)));
            }
            finally
            {
                _ = GdipDisposeImage(img);
            }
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

        if (!IsSupported)
        {
            return new ThumbnailResult(
                fullSource,
                origW > 0 ? origW : targetMax,
                origH > 0 ? origH : targetMax,
                FromCache: false);
        }

        return await Task.Run<Result<ThumbnailResult>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryLoadGdiImage(fullSource, out nint srcImg))
            {
                // Format unsupported by GDI+ (e.g., WebP) -> fall back safely to original file
                return new ThumbnailResult(
                    fullSource,
                    origW > 0 ? origW : targetMax,
                    origH > 0 ? origH : targetMax,
                    FromCache: false);
            }

            try
            {
                if (GdipGetImageWidth(srcImg, out uint sw) != 0 || GdipGetImageHeight(srcImg, out uint sh) != 0 || sw == 0 || sh == 0)
                    return new Error("Media.DecodeFailed", $"Failed to inspect '{fullSource}' dimensions.", ErrorType.Failure);

                var (tw, th) = ComputeFitDimensions((int)sw, (int)sh, targetMax);
                bool hasAlpha = HasMeaningfulAlpha(srcImg, (int)sw, (int)sh);
                string destPath = hasAlpha ? thumbPng : thumbJpg;
                string tmpPath = Path.Combine(thumbsDir, $".tmp_{Guid.NewGuid():N}{(hasAlpha ? ".png" : ".jpg")}");

                try
                {
                    var saveErr = RenderResizedToFile(srcImg, tw, th, tmpPath, asJpeg: !hasAlpha, jpegQuality: 82, preserveAlpha: hasAlpha);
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
            }
            finally
            {
                _ = GdipDisposeImage(srcImg);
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

        if (!IsSupported)
        {
            return new Error(
                "Media.ImageProcessingUnavailable",
                "Native image optimization requires Windows GDI+.",
                ErrorType.Failure);
        }

        return await Task.Run<Result<ImageOptimizationResult>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryLoadGdiImage(fullSource, out nint srcImg))
            {
                return new Error(
                    "Media.InvalidImage",
                    $"File '{fullSource}' is not a valid decodable raster image.",
                    ErrorType.Validation);
            }

            try
            {
                if (GdipGetImageWidth(srcImg, out uint sw) != 0 || GdipGetImageHeight(srcImg, out uint sh) != 0 || sw == 0 || sh == 0)
                    return new Error("Media.DecodeFailed", $"Could not read dimensions of '{fullSource}'.", ErrorType.Failure);

                int origW = (int)sw;
                int origH = (int)sh;
                int maxDim = Math.Clamp(opts.MaxDimensionPx, 256, 8192);
                int quality = Math.Clamp(opts.JpegQuality, 40, 100);
                var (targetW, targetH) = ComputeFitDimensions(origW, origH, maxDim);
                bool needsResize = targetW < origW || targetH < origH;

                bool isBmp = srcExt == ".bmp";
                bool isPng = srcExt == ".png";
                bool isJpg = srcExt is ".jpg" or ".jpeg";
                bool hasAlpha = HasMeaningfulAlpha(srcImg, origW, origH);
                bool convertToJpeg = isJpg ||
                    (opts.ConvertLargePngPhotosToJpeg && (isPng || isBmp) && !hasAlpha);

                string desiredExt = convertToJpeg ? ".jpg" : (isBmp ? ".png" : srcExt);
                if (desiredExt is not (".jpg" or ".png"))
                    desiredExt = ".png";

                Directory.CreateDirectory(fullDestDir);
                string actualDest = Path.Combine(fullDestDir, $"opt_{Guid.NewGuid():N}{desiredExt}");

                if (!needsResize && !isBmp && !convertToJpeg && isPng)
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

                var saveErr = RenderResizedToFile(srcImg, targetW, targetH, actualDest, asJpeg: desiredExt == ".jpg", jpegQuality: quality, preserveAlpha: hasAlpha);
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
            }
            finally
            {
                _ = GdipDisposeImage(srcImg);
            }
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

    private static bool HasMeaningfulAlpha(nint srcImg, int width, int height)
    {
        if (GdipGetImagePixelFormat(srcImg, out int fmt) != 0)
            return false;
        if ((fmt & PixelFormatAlphaFlag) == 0)
            return false;

        // Sample an up to 16x16 grid across the image to detect true transparency quickly
        int stepX = Math.Max(1, width / 16);
        int stepY = Math.Max(1, height / 16);
        for (int y = 0; y < height; y += stepY)
        {
            for (int x = 0; x < width; x += stepX)
            {
                if (GdipBitmapGetPixel(srcImg, x, y, out uint argb) == 0)
                {
                    if ((argb >> 24) < 250)
                        return true;
                }
            }
        }
        return false;
    }

    private static Error? RenderResizedToFile(nint srcImg, int targetW, int targetH, string destPath, bool asJpeg, int jpegQuality, bool preserveAlpha = true)
    {
        int pixelFormat = (!asJpeg && !preserveAlpha) ? PixelFormat24bppRgb : PixelFormat32bppArgb;
        if (GdipCreateBitmapFromScan0(targetW, targetH, 0, pixelFormat, nint.Zero, out nint destBmp) != 0 || destBmp == nint.Zero)
            return new Error("Media.EncodeFailed", "Failed to allocate destination bitmap.", ErrorType.Failure);

        try
        {
            if (GdipGetImageGraphicsContext(destBmp, out nint gfx) != 0 || gfx == nint.Zero)
                return new Error("Media.EncodeFailed", "Failed to create graphics context.", ErrorType.Failure);

            try
            {
                _ = GdipSetInterpolationMode(gfx, InterpolationModeHighQualityBicubic);
                _ = GdipSetSmoothingMode(gfx, SmoothingModeHighQuality);
                _ = GdipSetPixelOffsetMode(gfx, PixelOffsetModeHighQuality);
                _ = GdipSetCompositingQuality(gfx, CompositingQualityHighQuality);

                if (asJpeg)
                    _ = GdipGraphicsClear(gfx, 0xFFFFFFFFu);

                if (GdipDrawImageRectI(gfx, srcImg, 0, 0, targetW, targetH) != 0)
                    return new Error("Media.EncodeFailed", "Failed to render resized bitmap.", ErrorType.Failure);
            }
            finally
            {
                _ = GdipDeleteGraphics(gfx);
            }

            if (asJpeg)
            {
                var clsid = JpegEncoderClsid;
                nint qualityValPtr = Marshal.AllocHGlobal(sizeof(long));
                nint encParamsPtr = nint.Zero;
                try
                {
                    Marshal.WriteInt64(qualityValPtr, Math.Clamp(jpegQuality, 1, 100));
                    var ep = new SingleEncoderParameters
                    {
                        Count = 1,
                        Parameter = new EncoderParameterNative
                        {
                            Guid = EncoderQualityGuid,
                            NumberOfValues = 1,
                            Type = EncoderParameterValueTypeLong,
                            Value = qualityValPtr
                        }
                    };
                    encParamsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SingleEncoderParameters>());
                    Marshal.StructureToPtr(ep, encParamsPtr, fDeleteOld: false);

                    int saveStatus = GdipSaveImageToFile(destBmp, destPath, ref clsid, encParamsPtr);
                    if (saveStatus != 0)
                        return new Error("Media.EncodeFailed", $"GDI+ JPEG save failed with status {saveStatus}.", ErrorType.Failure);
                }
                finally
                {
                    if (encParamsPtr != nint.Zero) Marshal.FreeHGlobal(encParamsPtr);
                    Marshal.FreeHGlobal(qualityValPtr);
                }
            }
            else
            {
                var clsid = PngEncoderClsid;
                int saveStatus = GdipSaveImageToFile(destBmp, destPath, ref clsid, nint.Zero);
                if (saveStatus != 0)
                    return new Error("Media.EncodeFailed", $"GDI+ PNG save failed with status {saveStatus}.", ErrorType.Failure);
            }

            return null;
        }
        finally
        {
            _ = GdipDisposeImage(destBmp);
        }
    }

    private static bool TryLoadGdiImage(string filePath, out nint image)
    {
        image = nint.Zero;
        try
        {
            int status = GdipLoadImageFromFile(filePath, out image);
            return status == 0 && image != nint.Zero;
        }
        catch
        {
            image = nint.Zero;
            return false;
        }
    }

    private static bool EnsureGdiPlusInitialized()
    {
        if (_gdiInitialized) return _gdiAvailable;
        lock (InitLock)
        {
            if (_gdiInitialized) return _gdiAvailable;
            try
            {
                var input = new GdiplusStartupInput { GdiplusVersion = 1 };
                int status = GdiplusStartup(out _gdiToken, ref input, out _);
                _gdiAvailable = status == 0;
            }
            catch
            {
                _gdiAvailable = false;
            }
            _gdiInitialized = true;
            return _gdiAvailable;
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public nint DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupOutput
    {
        public nint NotificationHook;
        public nint NotificationUnhook;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderParameterNative
    {
        public Guid Guid;
        public uint NumberOfValues;
        public uint Type;
        public nint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SingleEncoderParameters
    {
        public uint Count;
        public EncoderParameterNative Parameter;
    }

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdiplusStartup(out nint token, ref GdiplusStartupInput input, out GdiplusStartupOutput output);

    [DllImport("gdiplus.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipLoadImageFromFile(string filename, out nint image);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageWidth(nint image, out uint width);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageHeight(nint image, out uint height);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImagePixelFormat(nint image, out int format);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipBitmapGetPixel(nint bitmap, int x, int y, out uint argb);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetInterpolationMode(nint graphics, int interpolationMode);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetSmoothingMode(nint graphics, int smoothingMode);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetPixelOffsetMode(nint graphics, int pixelOffsetMode);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetCompositingQuality(nint graphics, int compositingQuality);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGraphicsClear(nint graphics, uint color);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDrawImageRectI(nint graphics, nint image, int x, int y, int width, int height);

    [DllImport("gdiplus.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GdipSaveImageToFile(nint image, string filename, ref Guid clsidEncoder, nint encoderParams);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDeleteGraphics(nint graphics);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDisposeImage(nint image);
}
