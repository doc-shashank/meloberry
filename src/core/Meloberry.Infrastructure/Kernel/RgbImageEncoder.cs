using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Shared zero-NuGet raster encoder for 24-bit RGB bitmaps (PNG and Baseline JPEG with DPI and quality).
/// Uses Windows GDI+ in-memory streams on Windows with a compact managed PNG fallback for non-Windows hosts.
/// </summary>
public static class RgbImageEncoder
{
    private const int PixelFormat24bppRgb = 0x00021808;
    private const int EncoderParameterValueTypeLong = 4;

    private static readonly Guid PngEncoderClsid = new("557CF406-1A04-11D3-9A73-0000F81EF32E");
    private static readonly Guid JpegEncoderClsid = new("557CF401-1A04-11D3-9A73-0000F81EF32E");
    private static readonly Guid EncoderQualityGuid = new("1D5BE4B5-FA4A-452D-9CDD-5DB35105E7EB");

    private static readonly Lock InitLock = new();
    private static bool _gdiInitialized;
    private static bool _gdiAvailable;
    private static nint _gdiToken;

    public static byte[] EncodeRgb(byte[] rgbPixels, int width, int height, string format, int dpi = 150, int quality = 90)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Bitmap dimensions must be positive.");
        if (rgbPixels.Length < width * height * 3)
            throw new ArgumentException("RGB buffer is smaller than width * height * 3.", nameof(rgbPixels));

        bool isJpeg = string.Equals(format, "jpg", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(format, "jpeg", StringComparison.OrdinalIgnoreCase);

        if (OperatingSystem.IsWindows() && EnsureGdiPlusInitialized())
        {
            if (TryEncodeWithGdiPlus(rgbPixels, width, height, isJpeg, dpi, quality, out var encoded))
                return encoded;
        }

        // Cross-platform fallback (PNG) when running outside Windows GDI+
        return EncodeFallbackPng(rgbPixels, width, height, dpi);
    }

    private static bool TryEncodeWithGdiPlus(
        byte[] rgbPixels,
        int width,
        int height,
        bool isJpeg,
        int dpi,
        int quality,
        out byte[] result)
    {
        result = [];
        // GDI+ 24bppRgb expects BGR byte order with 4-byte aligned stride
        int stride = ((width * 3) + 3) & ~3;
        byte[] bgr = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            int srcRow = y * width * 3;
            int dstRow = y * stride;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + x * 3;
                int d = dstRow + x * 3;
                bgr[d] = rgbPixels[s + 2];     // B
                bgr[d + 1] = rgbPixels[s + 1]; // G
                bgr[d + 2] = rgbPixels[s];     // R
            }
        }

        GCHandle pin = GCHandle.Alloc(bgr, GCHandleType.Pinned);
        nint bitmap = nint.Zero;
        nint streamPtr = nint.Zero;
        nint qualityPtr = nint.Zero;
        nint paramsPtr = nint.Zero;

        try
        {
            int status = GdipCreateBitmapFromScan0(width, height, stride, PixelFormat24bppRgb, pin.AddrOfPinnedObject(), out bitmap);
            if (status != 0 || bitmap == nint.Zero)
                return false;

            float safeDpi = Math.Clamp(dpi, 36, 1200);
            // GDI+ truncates dpi/0.0254 when writing PNG pHYs; bias by half a pixel/m so it matches standard Math.Round(dpi / 0.0254)
            float gdiDpi = (float)(Math.Round(safeDpi / 0.0254) * 0.0254 + 0.001);
            _ = GdipBitmapSetResolution(bitmap, gdiDpi, gdiDpi);

            int hr = CreateStreamOnHGlobal(nint.Zero, true, out streamPtr);
            if (hr != 0 || streamPtr == nint.Zero)
                return false;

            Guid clsid = isJpeg ? JpegEncoderClsid : PngEncoderClsid;
            if (isJpeg)
            {
                long q = Math.Clamp(quality, 10, 100);
                qualityPtr = Marshal.AllocHGlobal(sizeof(long));
                Marshal.WriteInt64(qualityPtr, q);

                var ep = new SingleEncoderParameters
                {
                    Count = 1,
                    Parameter = new EncoderParameterNative
                    {
                        Guid = EncoderQualityGuid,
                        NumberOfValues = 1,
                        Type = EncoderParameterValueTypeLong,
                        Value = qualityPtr
                    }
                };
                paramsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SingleEncoderParameters>());
                Marshal.StructureToPtr(ep, paramsPtr, false);
            }

            status = GdipSaveImageToStream(bitmap, streamPtr, ref clsid, paramsPtr);
            if (status != 0)
                return false;

            hr = GetHGlobalFromStream(streamPtr, out nint hGlobal);
            if (hr != 0 || hGlobal == nint.Zero)
                return false;

            nuint sizeU = GlobalSize(hGlobal);
            if (sizeU == 0 || sizeU > int.MaxValue)
                return false;

            nint locked = GlobalLock(hGlobal);
            if (locked == nint.Zero)
                return false;

            try
            {
                int len = (int)sizeU;
                byte[] output = new byte[len];
                Marshal.Copy(locked, output, 0, len);
                result = output;
                return true;
            }
            finally
            {
                _ = GlobalUnlock(hGlobal);
            }
        }
        finally
        {
            if (paramsPtr != nint.Zero) Marshal.FreeHGlobal(paramsPtr);
            if (qualityPtr != nint.Zero) Marshal.FreeHGlobal(qualityPtr);
            if (streamPtr != nint.Zero) Marshal.Release(streamPtr);
            if (bitmap != nint.Zero) _ = GdipDisposeImage(bitmap);
            if (pin.IsAllocated) pin.Free();
        }
    }

    private static byte[] EncodeFallbackPng(byte[] rgbPixels, int width, int height, int dpi)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] ihdr = new byte[13];
        WriteBe32(ihdr, 0, width);
        WriteBe32(ihdr, 4, height);
        ihdr[8] = 8;
        ihdr[9] = 2; // RGB
        WriteChunk(ms, "IHDR", ihdr);

        int ppm = Math.Max(1, (int)Math.Round(dpi / 0.0254));
        byte[] phys = new byte[9];
        WriteBe32(phys, 0, ppm);
        WriteBe32(phys, 4, ppm);
        phys[8] = 1;
        WriteChunk(ms, "pHYs", phys);

        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            int rowBytes = width * 3;
            byte[] scanline = new byte[rowBytes + 1];
            for (int y = 0; y < height; y++)
            {
                scanline[0] = 0;
                Buffer.BlockCopy(rgbPixels, y * rowBytes, scanline, 1, rowBytes);
                zlib.Write(scanline, 0, scanline.Length);
            }
        }
        WriteChunk(ms, "IDAT", idatMs.ToArray());
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        byte[] lenBuf = new byte[4];
        WriteBe32(lenBuf, 0, data.Length);
        s.Write(lenBuf);
        byte[] typeBytes = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        s.Write(typeBytes);
        if (data.Length > 0) s.Write(data);
        uint crc = ComputeCrc32(typeBytes, data);
        byte[] crcBuf = new byte[4];
        WriteBe32(crcBuf, 0, unchecked((int)crc));
        s.Write(crcBuf);
    }

    private static void WriteBe32(byte[] buf, int off, int val)
    {
        buf[off] = (byte)((val >> 24) & 0xFF);
        buf[off + 1] = (byte)((val >> 16) & 0xFF);
        buf[off + 2] = (byte)((val >> 8) & 0xFF);
        buf[off + 3] = (byte)(val & 0xFF);
    }

    private static uint ComputeCrc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte x in a) crc = UpdateCrc(crc, x);
        foreach (byte x in b) crc = UpdateCrc(crc, x);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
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
                _gdiAvailable = GdiplusStartup(out _gdiToken, ref input, out _) == 0;
            }
            catch
            {
                _gdiAvailable = false;
            }
            _gdiInitialized = true;
            return _gdiAvailable;
        }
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

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipBitmapSetResolution(nint bitmap, float xdpi, float ydpi);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSaveImageToStream(nint image, nint stream, ref Guid clsidEncoder, nint encoderParams);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDisposeImage(nint image);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CreateStreamOnHGlobal(nint hGlobal, [MarshalAs(UnmanagedType.Bool)] bool deleteOnRelease, out nint ppstm);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int GetHGlobalFromStream(nint pstm, out nint phglobal);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nuint GlobalSize(nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);
}
