using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Cross-platform SkiaSharp raster encoder and RGB24 pixel-buffer bridge (PNG with DPI pHYs metadata,
/// Baseline JPEG, and WebP).
/// </summary>
public static class RgbImageEncoder
{
    public static byte[] EncodeRgb(byte[] rgbPixels, int width, int height, string format, int dpi = 150, int quality = 90)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Bitmap dimensions must be positive.");
        if (rgbPixels.Length < width * height * 3)
            throw new ArgumentException("RGB buffer is smaller than width * height * 3.", nameof(rgbPixels));

        using var bitmap = CreateBitmapFromRgb24(rgbPixels, width, height);
        var encodedFormat = ResolveFormat(format);
        int clampedQuality = Math.Clamp(quality, 10, 100);

        byte[] bytes;
        if (encodedFormat == SKEncodedImageFormat.Png)
        {
            using var pixmap = bitmap.PeekPixels()
                ?? throw new InvalidOperationException($"SkiaSharp failed to access pixels for {width}x{height} PNG.");
            using var data = pixmap.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.None, zLibLevel: 6))
                ?? throw new InvalidOperationException($"SkiaSharp failed to encode {width}x{height} image as PNG.");
            bytes = EnsurePngPhysChunk(data.ToArray(), Math.Clamp(dpi, 36, 1200));
        }
        else
        {
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(encodedFormat, clampedQuality)
                ?? throw new InvalidOperationException($"SkiaSharp failed to encode {width}x{height} image as {encodedFormat}.");
            bytes = data.ToArray();
        }

        return bytes;
    }

    internal static SKBitmap CreateBitmapFromRgb24(byte[] rgbPixels, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var bitmap = new SKBitmap(info);
        int pixelCount = width * height;
        var rgba = new byte[pixelCount * 4];
        for (int i = 0, s = 0, d = 0; i < pixelCount; i++, s += 3, d += 4)
        {
            rgba[d] = rgbPixels[s];
            rgba[d + 1] = rgbPixels[s + 1];
            rgba[d + 2] = rgbPixels[s + 2];
            rgba[d + 3] = 255;
        }

        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        return bitmap;
    }

    internal static void CopyBitmapToRgb24(SKBitmap bitmap, byte[] rgbPixels, int width, int height)
    {
        int pixelCount = width * height;
        var rgba = new byte[pixelCount * 4];
        Marshal.Copy(bitmap.GetPixels(), rgba, 0, rgba.Length);
        for (int i = 0, s = 0, d = 0; i < pixelCount; i++, s += 4, d += 3)
        {
            rgbPixels[d] = rgba[s];
            rgbPixels[d + 1] = rgba[s + 1];
            rgbPixels[d + 2] = rgba[s + 2];
        }
    }

    private static SKEncodedImageFormat ResolveFormat(string? format)
    {
        if (string.Equals(format, "jpg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(format, "jpeg", StringComparison.OrdinalIgnoreCase))
            return SKEncodedImageFormat.Jpeg;

        if (string.Equals(format, "webp", StringComparison.OrdinalIgnoreCase))
            return SKEncodedImageFormat.Webp;

        return SKEncodedImageFormat.Png;
    }

    private static byte[] EnsurePngPhysChunk(byte[] png, int dpi)
    {
        // PNG signature (8) + IHDR chunk (4 len + 4 type + 13 data + 4 crc = 25) = 33 bytes
        if (png.Length < 33 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47)
            return png;

        // If pHYs is already present, leave untouched
        for (int i = 8; i + 8 <= png.Length;)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(i, 4));
            if (png.AsSpan(i + 4, 4).SequenceEqual("pHYs"u8))
                return png;
            long next = i + 12L + chunkLen;
            if (next <= i || next > png.Length)
                break;
            i = (int)next;
        }

        int ppm = Math.Max(1, (int)Math.Round(dpi / 0.0254));
        byte[] physChunk = new byte[4 + 4 + 9 + 4];
        BinaryPrimitives.WriteInt32BigEndian(physChunk.AsSpan(0, 4), 9);
        physChunk[4] = (byte)'p';
        physChunk[5] = (byte)'H';
        physChunk[6] = (byte)'Y';
        physChunk[7] = (byte)'s';
        BinaryPrimitives.WriteInt32BigEndian(physChunk.AsSpan(8, 4), ppm);
        BinaryPrimitives.WriteInt32BigEndian(physChunk.AsSpan(12, 4), ppm);
        physChunk[16] = 1; // meters
        uint crc = ComputeCrc32(physChunk.AsSpan(4, 13));
        BinaryPrimitives.WriteUInt32BigEndian(physChunk.AsSpan(17, 4), crc);

        var output = new byte[png.Length + physChunk.Length];
        Buffer.BlockCopy(png, 0, output, 0, 33);
        Buffer.BlockCopy(physChunk, 0, output, 33, physChunk.Length);
        Buffer.BlockCopy(png, 33, output, 33 + physChunk.Length, png.Length - 33);
        return output;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }
}
