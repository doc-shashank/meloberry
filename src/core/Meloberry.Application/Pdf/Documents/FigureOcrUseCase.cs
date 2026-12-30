using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Pdf.Documents;

public sealed record RunFigureOcrCommand(
    string Address,
    bool SaveAsMasks = false,
    int Dpi = 200,
    string? Style = null,
    string? ColorHex = null);

public sealed record OcrDetectedBoxDto(
    int Index,
    string Text,
    BoundingBox BoundingBoxPts,
    double NormX,
    double NormY,
    double NormWidth,
    double NormHeight);

public sealed record RunFigureOcrResponse(
    string FigureId,
    int PageNumber,
    string Engine,
    string FullText,
    IReadOnlyList<OcrDetectedBoxDto> Boxes,
    int SavedMaskCount);

public sealed class RunFigureOcrHandler(
    AddressResolver resolver,
    IDocumentWorkspaceRepository repository,
    IPdfPageRenderer pageRenderer,
    IPdfOcrEngine ocrEngine,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<RunFigureOcrResponse>> HandleAsync(
        RunFigureOcrCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!ocrEngine.IsAvailable)
            return new Error("Pdf.OcrUnavailable", "Windows local OCR is not available on this system.", ErrorType.Failure);

        var ownerRes = await resolver.ResolveSingleFigureAsync(command.Address, cancellationToken);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var owner = ownerRes.Value;
        var (doc, fig) = (owner.Document, owner.Figure);
        var page = doc.GetPage(fig.PageNumber);
        if (page is null) return DocumentErrors.InvalidPageNumber(fig.PageNumber, doc.PageCount);
        if (!workingDirectoryProvider.FileExists(doc.StoredPdfPath))
            return DocumentErrors.PdfFileNotFound(doc.StoredPdfPath);

        int dpi = Math.Clamp(command.Dpi <= 0 ? 200 : command.Dpi, 100, 360);
        var sessionRes = await pageRenderer.OpenSessionAsync(doc.StoredPdfPath, cancellationToken);
        if (!sessionRes.IsSuccess) return sessionRes.Error!;

        const int ocrPaddingPx = 4;
        RenderedRgbBitmap bitmap;
        await using (sessionRes.Value)
        {
            var renderRes = await sessionRes.Value.RenderRegionAsync(fig.PageNumber, page, fig.BoundingBox, dpi, paddingPx: ocrPaddingPx, cancellationToken);
            if (!renderRes.IsSuccess) return renderRes.Error!;
            bitmap = renderRes.Value;
        }

        var ocrRes = await ocrEngine.RecognizeBitmapAsync(bitmap, cancellationToken);
        if (!ocrRes.IsSuccess) return ocrRes.Error!;

        var renderedCropBoxPts = OcrLabelGrouper.ComputeRenderedCropBoxPts(fig.BoundingBox, page, dpi, ocrPaddingPx);
        var groupedLabels = OcrLabelGrouper.GroupOcrWordsIntoLabels(ocrRes.Value, renderedCropBoxPts, bitmap.Width, bitmap.Height);

        var boxes = new List<OcrDetectedBoxDto>(groupedLabels.Count);
        int idx = 1;
        double figW = Math.Max(1.0, fig.BoundingBox.Width);
        double figH = Math.Max(1.0, fig.BoundingBox.Height);

        foreach (var label in groupedLabels)
        {
            var ptBox = label.BoundingBox.ClampToPage(page.WidthPts, page.HeightPts, 1, 1, 1, 1);
            double nx = Math.Clamp((ptBox.X - fig.BoundingBox.X) / figW, 0, 1);
            double ny = Math.Clamp((ptBox.Y - fig.BoundingBox.Y) / figH, 0, 1);
            double nw = Math.Clamp(ptBox.Width / figW, 0.002, 1 - nx);
            double nh = Math.Clamp(ptBox.Height / figH, 0.002, 1 - ny);

            boxes.Add(new OcrDetectedBoxDto(
                idx++,
                label.Text,
                ptBox,
                Math.Round(nx, 4),
                Math.Round(ny, 4),
                Math.Round(nw, 4),
                Math.Round(nh, 4)));
        }

        int savedCount = 0;
        if (command.SaveAsMasks && boxes.Count > 0)
        {
            var style = ObfuscationStyle.Solid;
            if (!string.IsNullOrWhiteSpace(command.Style) && !FigureLabelMask.TryParseStyle(command.Style, out style))
                return FigureErrors.InvalidObfuscationStyle(command.Style);

            string? normColor = null;
            if (!string.IsNullOrWhiteSpace(command.ColorHex) && !FigureLabelMask.TryNormalizeColorHex(command.ColorHex, out normColor))
                return FigureErrors.InvalidColorHex(command.ColorHex);

            foreach (var box in boxes)
            {
                if (fig.CaptionBoundingBox is { } cap && box.BoundingBoxPts.ComputeContainment(cap) >= 0.50)
                    continue;
                if (fig.LabelMasks.Any(existing => existing.BoundingBox.ComputeIoU(box.BoundingBoxPts) >= 0.55))
                    continue;

                var addRes = fig.AddLabelMask(box.BoundingBoxPts, page, box.Text, style, normColor);
                if (addRes.IsSuccess) savedCount++;
            }

            if (savedCount > 0)
                await repository.SaveDocumentAsync(doc, cancellationToken);
        }

        return new RunFigureOcrResponse(
            fig.Id,
            fig.PageNumber,
            ocrRes.Value.Engine,
            ocrRes.Value.FullText,
            boxes,
            savedCount);
    }
}
