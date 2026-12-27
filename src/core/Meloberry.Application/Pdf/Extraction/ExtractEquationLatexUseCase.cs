using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Pdf.Extraction;

public sealed record ExtractEquationLatexCommand(
    string Target,
    int? PageNumber = null,
    BoundingBox? RegionPts = null);

public sealed record ExtractEquationLatexResponse(
    string DocumentId,
    string? FigureId,
    int PageNumber,
    string Latex,
    string Source,
    double Confidence,
    string PlainText,
    bool RecommendImageFallback,
    string? Diagnostic = null);

public sealed class ExtractEquationLatexHandler(
    AddressResolver resolver,
    IEquationLatexExtractor equationExtractor)
{
    public async Task<Result<ExtractEquationLatexResponse>> HandleAsync(
        ExtractEquationLatexCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        string target = command.Target.Trim();
        var singleRes = await resolver.ResolveSingleFigureAsync(target, cancellationToken);
        if (singleRes.IsSuccess)
        {
            var owner = singleRes.Value;
            var region = command.RegionPts ?? owner.Figure.BoundingBox;
            if (command.RegionPts is not null)
            {
                var page = owner.Document.GetPage(owner.Figure.PageNumber);
                if (page is not null)
                {
                    var boundsCheck = command.RegionPts.ValidateWithinPage(page.WidthPts, page.HeightPts);
                    if (!boundsCheck.IsSuccess)
                        return boundsCheck.Error!;
                }
            }

            var res = await equationExtractor.ExtractEquationAsync(
                owner.Document.StoredPdfPath,
                owner.Figure.PageNumber,
                region,
                cancellationToken);
            if (!res.IsSuccess) return res.Error!;
            var eq = res.Value;
            return new ExtractEquationLatexResponse(
                owner.Document.Id, owner.Figure.Id, owner.Figure.PageNumber,
                eq.Latex, eq.Source, eq.Confidence, eq.PlainText, eq.RecommendImageFallback, eq.Diagnostic);
        }

        if (command.PageNumber.HasValue && command.RegionPts is not null)
        {
            var docRes = await resolver.ResolveTargetAsync(target, cancellationToken);
            if (!docRes.IsSuccess) return docRes.Error!;
            var doc = docRes.Value.DocumentContext.Document;
            if (command.PageNumber.Value < 1 || command.PageNumber.Value > doc.PageCount)
                return DocumentErrors.InvalidPageNumber(command.PageNumber.Value, doc.PageCount);

            var page = doc.GetPage(command.PageNumber.Value);
            if (page is not null)
            {
                var boundsCheck = command.RegionPts.ValidateWithinPage(page.WidthPts, page.HeightPts);
                if (!boundsCheck.IsSuccess)
                    return boundsCheck.Error!;
            }

            var res = await equationExtractor.ExtractEquationAsync(
                doc.StoredPdfPath,
                command.PageNumber.Value,
                command.RegionPts,
                cancellationToken);
            if (!res.IsSuccess) return res.Error!;
            var eq = res.Value;
            return new ExtractEquationLatexResponse(
                doc.Id, null, command.PageNumber.Value,
                eq.Latex, eq.Source, eq.Confidence, eq.PlainText, eq.RecommendImageFallback, eq.Diagnostic);
        }

        return singleRes.Error!;
    }
}
