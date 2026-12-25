using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Pdf.Analysis;

public sealed record PdfOcrWord(
    string Text,
    BoundingBox PixelBounds);

public sealed record PdfOcrLine(
    string Text,
    BoundingBox PixelBounds,
    IReadOnlyList<PdfOcrWord> Words);

public sealed record PdfOcrResult(
    string FullText,
    IReadOnlyList<PdfOcrLine> Lines,
    double AverageConfidence,
    string Engine);

/// <summary>
/// Local, offline OCR engine (backed by native Windows.Media.Ocr on Windows 10/11)
/// for reading text inside scanned pages, raster diagrams, and image-only equations.
/// </summary>
public interface IPdfOcrEngine
{
    bool IsAvailable { get; }
    string EngineName { get; }
    Task<Result<PdfOcrResult>> RecognizeBitmapAsync(
        RenderedRgbBitmap bitmap,
        CancellationToken cancellationToken = default);
}

public sealed record ExtractedEquationLatex(
    string Latex,
    string Source,
    double Confidence,
    string PlainText,
    bool RecommendImageFallback,
    string? Diagnostic = null);

public interface IEquationLatexExtractor
{
    Task<Result<ExtractedEquationLatex>> ExtractEquationAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        CancellationToken cancellationToken = default);
}
