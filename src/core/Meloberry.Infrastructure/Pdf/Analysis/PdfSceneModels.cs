using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Analysis;

public sealed record ParsedImagePlacement(BoundingBox Box);

public sealed record ParsedVectorSegment(double X1, double Y1, double X2, double Y2);

public sealed record ParsedVectorShape(
    bool IsRectangle,
    BoundingBox Bounds,
    int SegmentCount,
    IReadOnlyList<ParsedVectorSegment>? Segments = null,
    bool IsFilled = false);

public sealed record ParsedTextSpan(
    double X,
    double Y,
    double Width,
    double FontSize,
    string Text,
    double Height = 0,
    PdfQuad? Quad = null,
    string? FontName = null,
    bool IsBold = false,
    bool IsItalic = false)
{
    public double EffectiveHeight => Height > 0 ? Height : Math.Max(8.0, FontSize * 1.18);
    public double Bottom => Y + EffectiveHeight;
    public double Right => X + Width;
}

public sealed record ParsedPageScene(
    PdfPageInfo PageInfo,
    IReadOnlyList<ParsedImagePlacement> ImagePlacements,
    IReadOnlyList<ParsedVectorShape> VectorShapes,
    IReadOnlyList<ParsedTextSpan> TextSpans);

internal sealed record PageCaptionAnchor(
    string Text,
    BoundingBox Box,
    ParsedFigureCaption Parsed);
