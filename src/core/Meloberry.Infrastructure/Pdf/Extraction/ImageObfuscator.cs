using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Kernel;
using SkiaSharp;

namespace Meloberry.Infrastructure.Pdf.Extraction;

/// <summary>
/// SkiaSharp-backed label obfuscation engine operating on rendered RGB crop buffers.
/// </summary>
internal static class ImageObfuscator
{
    private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions NearestSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);

    public static void ApplyMask(
        byte[] rgb,
        int imgW,
        int imgH,
        int x,
        int y,
        int w,
        int h,
        ObfuscationStyle style,
        string? colorHex)
    {
        if (imgW <= 0 || imgH <= 0)
            return;

        int rx = Math.Clamp(x, 0, Math.Max(0, imgW - 1));
        int ry = Math.Clamp(y, 0, Math.Max(0, imgH - 1));
        int rw = Math.Clamp(w, 1, imgW - rx);
        int rh = Math.Clamp(h, 1, imgH - ry);

        var clipRect = SKRectI.Create(rx, ry, rw, rh);
        ApplyObfuscation(rgb, imgW, imgH, clipRect, polygonPath: null, style, colorHex);
    }

    public static void ApplyPolygonMask(
        byte[] rgb,
        int imgW,
        int imgH,
        IReadOnlyList<(double X, double Y)> pxVertices,
        ObfuscationStyle style,
        string? colorHex)
    {
        if (pxVertices.Count < 3 || imgW <= 0 || imgH <= 0)
            return;

        int rx = Math.Clamp((int)Math.Floor(pxVertices.Min(p => p.X)), 0, Math.Max(0, imgW - 1));
        int ry = Math.Clamp((int)Math.Floor(pxVertices.Min(p => p.Y)), 0, Math.Max(0, imgH - 1));
        int mr = Math.Clamp((int)Math.Ceiling(pxVertices.Max(p => p.X)), rx + 1, imgW);
        int mb = Math.Clamp((int)Math.Ceiling(pxVertices.Max(p => p.Y)), ry + 1, imgH);
        int rw = Math.Max(1, mr - rx);
        int rh = Math.Max(1, mb - ry);

        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        path.MoveTo((float)pxVertices[0].X, (float)pxVertices[0].Y);
        for (int i = 1; i < pxVertices.Count; i++)
            path.LineTo((float)pxVertices[i].X, (float)pxVertices[i].Y);
        path.Close();

        ApplyObfuscation(rgb, imgW, imgH, SKRectI.Create(rx, ry, rw, rh), path, style, colorHex);
    }

    private static void ApplyObfuscation(
        byte[] rgb,
        int imgW,
        int imgH,
        SKRectI bounds,
        SKPath? polygonPath,
        ObfuscationStyle style,
        string? colorHex)
    {
        using var bitmap = RgbImageEncoder.CreateBitmapFromRgb24(rgb, imgW, imgH);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Save();
            if (polygonPath is not null)
                canvas.ClipPath(polygonPath, SKClipOperation.Intersect, antialias: false);
            else
                canvas.ClipRect(bounds, SKClipOperation.Intersect, antialias: false);

            switch (style)
            {
                case ObfuscationStyle.Whiteout:
                {
                    var bg = SampleBorderMedianColor(rgb, imgW, imgH, bounds, polygonPath);
                    using var fillPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = bg, IsAntialias = false };
                    canvas.DrawRect(bounds, fillPaint);
                    break;
                }
                case ObfuscationStyle.Blur:
                {
                    float sigma = Math.Clamp(Math.Min(bounds.Width, bounds.Height) / 6f, 3f, 18f);
                    using var regionBmp = ExtractRegionBitmap(bitmap, bounds);
                    using var regionImg = SKImage.FromBitmap(regionBmp);
                    using var blurFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
                    using var blurPaint = new SKPaint { ImageFilter = blurFilter, IsAntialias = false };
                    canvas.DrawImage(regionImg, bounds.Left, bounds.Top, blurPaint);
                    break;
                }
                case ObfuscationStyle.Pixelate:
                {
                    int blockSize = Math.Clamp(Math.Min(bounds.Width, bounds.Height) / 4, 6, 20);
                    int smallW = Math.Max(1, (int)Math.Round((double)bounds.Width / blockSize));
                    int smallH = Math.Max(1, (int)Math.Round((double)bounds.Height / blockSize));
                    using var regionBmp = ExtractRegionBitmap(bitmap, bounds);
                    using var regionImg = SKImage.FromBitmap(regionBmp);
                    using var smallBmp = new SKBitmap(new SKImageInfo(smallW, smallH, SKColorType.Rgba8888, SKAlphaType.Opaque));
                    using (var smallCanvas = new SKCanvas(smallBmp))
                    {
                        smallCanvas.DrawImage(regionImg, new SKRect(0, 0, smallW, smallH), LinearSampling);
                    }
                    using var smallImg = SKImage.FromBitmap(smallBmp);
                    canvas.DrawImage(smallImg, new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), NearestSampling);
                    break;
                }
                default:
                {
                    var (r, g, b) = FigureLabelMask.ParseRgbOrDefault(colorHex);
                    var fill = new SKColor(r, g, b);
                    var border = new SKColor((byte)(r * 0.75), (byte)(g * 0.75), (byte)(b * 0.75));
                    using var fillPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = fill, IsAntialias = false };
                    using var strokePaint = new SKPaint { Style = SKPaintStyle.Stroke, Color = border, StrokeWidth = 2f, IsAntialias = false };
                    canvas.DrawRect(bounds, fillPaint);
                    if (polygonPath is not null)
                        canvas.DrawPath(polygonPath, strokePaint);
                    else
                        canvas.DrawRect(new SKRect(bounds.Left, bounds.Top, bounds.Right - 1, bounds.Bottom - 1), strokePaint);
                    break;
                }
            }

            canvas.Restore();
        }

        RgbImageEncoder.CopyBitmapToRgb24(bitmap, rgb, imgW, imgH);
    }

    private static SKBitmap ExtractRegionBitmap(SKBitmap source, SKRectI bounds)
    {
        var region = new SKBitmap(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var srcImg = SKImage.FromBitmap(source);
        using var rc = new SKCanvas(region);
        rc.DrawImage(srcImg, bounds, new SKRect(0, 0, bounds.Width, bounds.Height), NearestSampling);
        return region;
    }

    private static SKColor SampleBorderMedianColor(
        byte[] rgb,
        int imgW,
        int imgH,
        SKRectI bounds,
        SKPath? polygonPath)
    {
        var rSamples = new List<byte>();
        var gSamples = new List<byte>();
        var bSamples = new List<byte>();

        void AddPixel(int px, int py)
        {
            int idx = (py * imgW + px) * 3;
            rSamples.Add(rgb[idx]);
            gSamples.Add(rgb[idx + 1]);
            bSamples.Add(rgb[idx + 2]);
        }

        int sx0 = Math.Max(0, bounds.Left - 2);
        int sx1 = Math.Min(imgW - 1, bounds.Right + 1);
        int sy0 = Math.Max(0, bounds.Top - 2);
        int sy1 = Math.Min(imgH - 1, bounds.Bottom + 1);

        if (polygonPath is null)
        {
            foreach (int py in (ReadOnlySpan<int>)[bounds.Top - 2, bounds.Top - 1, bounds.Bottom, bounds.Bottom + 1])
                if (py >= 0 && py < imgH)
                    for (int px = sx0; px <= sx1; px++) AddPixel(px, py);
            foreach (int px in (ReadOnlySpan<int>)[bounds.Left - 2, bounds.Left - 1, bounds.Right, bounds.Right + 1])
                if (px >= 0 && px < imgW)
                    for (int py = sy0; py <= sy1; py++) AddPixel(px, py);
        }
        else
        {
            for (int py = sy0; py <= sy1; py++)
            {
                for (int px = sx0; px <= sx1; px++)
                {
                    if (polygonPath.Contains(px + 0.5f, py + 0.5f))
                        continue;

                    if (polygonPath.Contains(px - 1.5f, py + 0.5f) ||
                        polygonPath.Contains(px + 2.5f, py + 0.5f) ||
                        polygonPath.Contains(px + 0.5f, py - 1.5f) ||
                        polygonPath.Contains(px + 0.5f, py + 2.5f))
                    {
                        AddPixel(px, py);
                    }
                }
            }
        }

        if (rSamples.Count == 0)
            return SKColors.White;

        rSamples.Sort();
        gSamples.Sort();
        bSamples.Sort();
        int mid = rSamples.Count / 2;
        return new SKColor(rSamples[mid], gSamples[mid], bSamples[mid]);
    }
}
