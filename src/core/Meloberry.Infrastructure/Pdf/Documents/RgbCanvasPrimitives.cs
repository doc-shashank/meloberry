using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Documents;

/// <summary>
/// Shared PDF-to-crop bounds geometry helper used by page rendering and figure extraction.
/// </summary>
internal static class RgbCanvasPrimitives
{
    public static (double LeftPts, double TopPts, double WidthPts, double HeightPts) ComputeCroppedBoundsPts(
        BoundingBox regionPts,
        PdfPageInfo pageInfo,
        int dpi,
        int paddingPx)
    {
        double padPts = paddingPx * (72.0 / Math.Max(72, dpi));
        double left = Math.Clamp(regionPts.X - padPts, 0.0, Math.Max(0.0, pageInfo.WidthPts - 0.5));
        double top = Math.Clamp(regionPts.Y - padPts, 0.0, Math.Max(0.0, pageInfo.HeightPts - 0.5));
        double right = Math.Clamp(regionPts.Right + padPts, left + 0.5, pageInfo.WidthPts);
        double bottom = Math.Clamp(regionPts.Bottom + padPts, top + 0.5, pageInfo.HeightPts);
        return (left, top, right - left, bottom - top);
    }
}
