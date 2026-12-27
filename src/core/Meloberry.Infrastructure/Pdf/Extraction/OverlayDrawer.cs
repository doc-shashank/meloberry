using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Kernel;
using SkiaSharp;

namespace Meloberry.Infrastructure.Pdf.Extraction;

/// <summary>
/// Draws visual inspection bounding-box overlays onto full rendered PDF page bitmaps using SkiaSharp.
/// </summary>
internal static class OverlayDrawer
{
    private static readonly SKColor FigureBoxColor = new(37, 99, 235);
    private static readonly SKColor CaptionBoxColor = new(5, 150, 105);
    private static readonly SKColor MaskBoxColor = new(220, 38, 38);
    private static readonly SKColor MaskHatchColor = new(220, 38, 38, 128);

    public static void DrawPageOverlay(
        byte[] rgb,
        int imgW,
        int imgH,
        PdfPageInfo page,
        IReadOnlyList<DocumentFigure> pageFigures)
    {
        if (imgW <= 0 || imgH <= 0 || pageFigures.Count == 0)
            return;

        double scaleX = imgW / Math.Max(1.0, page.WidthPts);
        double scaleY = imgH / Math.Max(1.0, page.HeightPts);
        int badgeScale = imgW >= 1200 ? 2 : 1;

        using var bitmap = RgbImageEncoder.CreateBitmapFromRgb24(rgb, imgW, imgH);
        using (var canvas = new SKCanvas(bitmap))
        using (var figureStroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = FigureBoxColor, StrokeWidth = 3f, IsAntialias = true })
        using (var badgeFill = new SKPaint { Style = SKPaintStyle.Fill, Color = FigureBoxColor, IsAntialias = false })
        using (var badgeTextPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.White, IsAntialias = true })
        using (var badgeFont = new SKFont(SKTypeface.Default, size: 10f * badgeScale))
        using (var dashEffect = SKPathEffect.CreateDash([8f, 5f], 0f))
        using (var captionStroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = CaptionBoxColor, StrokeWidth = 2f, PathEffect = dashEffect, IsAntialias = true })
        using (var maskStroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = MaskBoxColor, StrokeWidth = 2f, IsAntialias = true })
        using (var hatchPaint = new SKPaint { Style = SKPaintStyle.Stroke, Color = MaskHatchColor, StrokeWidth = 1f, IsAntialias = false })
        {
            foreach (var fig in pageFigures)
            {
                var (fx, fy, fw, fh) = ToPixelBox(fig.BoundingBox, scaleX, scaleY, imgW, imgH);
                canvas.DrawRect(new SKRect(fx, fy, fx + fw, fy + fh), figureStroke);

                string badgeText = $"#{fig.Index}";
                float textW = badgeFont.MeasureText(badgeText, badgeTextPaint);
                float badgeW = Math.Min(imgW - fx, textW + 8f * badgeScale);
                float badgeH = Math.Min(imgH, 13f * badgeScale);
                float badgeY = fy >= badgeH ? fy - badgeH : fy;
                canvas.DrawRect(new SKRect(fx, badgeY, fx + badgeW, badgeY + badgeH), badgeFill);
                canvas.DrawText(badgeText, fx + 4f * badgeScale, badgeY + badgeH - 3f * badgeScale, SKTextAlign.Left, badgeFont, badgeTextPaint);

                if (fig.CaptionBoundingBox is not null)
                {
                    var (cx, cy, cw, ch) = ToPixelBox(fig.CaptionBoundingBox, scaleX, scaleY, imgW, imgH);
                    canvas.DrawRect(new SKRect(cx, cy, cx + cw, cy + ch), captionStroke);
                }

                foreach (var mask in fig.LabelMasks)
                {
                    var (mx, my, mw, mh) = ToPixelBox(mask.BoundingBox, scaleX, scaleY, imgW, imgH);
                    if (mask.Polygon is { Points.Count: >= 3 } poly)
                    {
                        using var path = new SKPath();
                        var p0 = poly.Points[0];
                        path.MoveTo((float)(p0.X * scaleX), (float)(p0.Y * scaleY));
                        for (int i = 1; i < poly.Points.Count; i++)
                            path.LineTo((float)(poly.Points[i].X * scaleX), (float)(poly.Points[i].Y * scaleY));
                        path.Close();
                        canvas.DrawPath(path, maskStroke);
                    }
                    else
                    {
                        var maskRect = new SKRect(mx, my, mx + mw, my + mh);
                        canvas.DrawRect(maskRect, maskStroke);
                        DrawDiagonalHatch(canvas, maskRect, hatchPaint, spacing: 8f);
                    }
                }
            }
        }

        RgbImageEncoder.CopyBitmapToRgb24(bitmap, rgb, imgW, imgH);
    }

    private static void DrawDiagonalHatch(SKCanvas canvas, SKRect rect, SKPaint paint, float spacing)
    {
        canvas.Save();
        canvas.ClipRect(rect);
        for (float d = -rect.Height; d <= rect.Width; d += spacing)
        {
            canvas.DrawLine(rect.Left + d, rect.Bottom, rect.Left + d + rect.Height, rect.Top, paint);
        }
        canvas.Restore();
    }

    private static (int X, int Y, int W, int H) ToPixelBox(BoundingBox box, double scaleX, double scaleY, int imgW, int imgH)
    {
        int x = Math.Clamp((int)Math.Floor(box.X * scaleX), 0, Math.Max(0, imgW - 2));
        int y = Math.Clamp((int)Math.Floor(box.Y * scaleY), 0, Math.Max(0, imgH - 2));
        int right = Math.Clamp((int)Math.Ceiling(box.Right * scaleX), x + 1, imgW - 1);
        int bottom = Math.Clamp((int)Math.Ceiling(box.Bottom * scaleY), y + 1, imgH - 1);
        return (x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }
}
