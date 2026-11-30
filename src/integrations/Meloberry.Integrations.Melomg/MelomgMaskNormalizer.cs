using Meloberry.Application.Abstractions;
using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;

namespace Meloberry.Integrations.Melomg;

public static class MelomgMaskNormalizer
{
    public static NormalizedMaskBoxDto NormalizePixelMask(
        int index,
        int pixelX,
        int pixelY,
        int pixelWidth,
        int pixelHeight,
        int imagePixelWidth,
        int imagePixelHeight,
        string? labelText,
        string style)
    {
        if (imagePixelWidth <= 0 || imagePixelHeight <= 0)
            return new NormalizedMaskBoxDto(index, 0.0, 0.0, 0.0, 0.0, NormalizeLabel(labelText), NormalizeStyle(style));

        double imgW = imagePixelWidth;
        double imgH = imagePixelHeight;
        double x = Math.Clamp(pixelX / imgW, 0.0, 1.0);
        double y = Math.Clamp(pixelY / imgH, 0.0, 1.0);
        double w = Math.Clamp(pixelWidth / imgW, 0.0, 1.0 - x);
        double h = Math.Clamp(pixelHeight / imgH, 0.0, 1.0 - y);

        return new NormalizedMaskBoxDto(index, x, y, w, h, NormalizeLabel(labelText), NormalizeStyle(style));
    }

    public static NormalizedMaskBoxDto NormalizeAppliedMask(
        AppliedMaskInfo mask,
        int imagePixelWidth,
        int imagePixelHeight) =>
        NormalizePixelMask(
            mask.Index,
            mask.PixelX,
            mask.PixelY,
            mask.PixelWidth,
            mask.PixelHeight,
            imagePixelWidth,
            imagePixelHeight,
            mask.Text,
            mask.Style);

    public static NormalizedMaskBoxDto NormalizePointMask(
        int index,
        BoundingBox maskBoxPts,
        BoundingBox figureBoxPts,
        string? labelText,
        string style)
    {
        if (figureBoxPts.Width <= 0 || figureBoxPts.Height <= 0)
            return new NormalizedMaskBoxDto(index, 0.0, 0.0, 0.0, 0.0, NormalizeLabel(labelText), NormalizeStyle(style));

        double x = Math.Clamp((maskBoxPts.X - figureBoxPts.X) / figureBoxPts.Width, 0.0, 1.0);
        double y = Math.Clamp((maskBoxPts.Y - figureBoxPts.Y) / figureBoxPts.Height, 0.0, 1.0);
        double w = Math.Clamp(maskBoxPts.Width / figureBoxPts.Width, 0.0, 1.0 - x);
        double h = Math.Clamp(maskBoxPts.Height / figureBoxPts.Height, 0.0, 1.0 - y);

        return new NormalizedMaskBoxDto(index, x, y, w, h, NormalizeLabel(labelText), NormalizeStyle(style));
    }

    private static string? NormalizeLabel(string? labelText) =>
        string.IsNullOrWhiteSpace(labelText) ? null : labelText.Trim();

    private static string NormalizeStyle(string? style) =>
        string.IsNullOrWhiteSpace(style) ? "solid" : style.Trim().ToLowerInvariant();
}
