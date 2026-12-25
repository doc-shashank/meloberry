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

        RenderedRgbBitmap bitmap;
        await using (sessionRes.Value)
        {
            var renderRes = await sessionRes.Value.RenderRegionAsync(fig.PageNumber, page, fig.BoundingBox, dpi, paddingPx: 4, cancellationToken);
            if (!renderRes.IsSuccess) return renderRes.Error!;
            bitmap = renderRes.Value;
        }

        var ocrRes = await ocrEngine.RecognizeBitmapAsync(bitmap, cancellationToken);
        if (!ocrRes.IsSuccess) return ocrRes.Error!;

        var boxes = new List<OcrDetectedBoxDto>();
        int idx = 1;
        double bmpW = Math.Max(1.0, bitmap.Width);
        double bmpH = Math.Max(1.0, bitmap.Height);

        foreach (var line in ocrRes.Value.Lines)
        {
            foreach (var word in line.Words)
            {
                string txt = word.Text.Trim();
                if (txt.Length == 0) continue;

                double nx = Math.Clamp(word.PixelBounds.X / bmpW, 0, 1);
                double ny = Math.Clamp(word.PixelBounds.Y / bmpH, 0, 1);
                double nw = Math.Clamp(word.PixelBounds.Width / bmpW, 0.002, 1 - nx);
                double nh = Math.Clamp(word.PixelBounds.Height / bmpH, 0.002, 1 - ny);

                double ptX = fig.BoundingBox.X + nx * fig.BoundingBox.Width;
                double ptY = fig.BoundingBox.Y + ny * fig.BoundingBox.Height;
                double ptW = Math.Max(1.0, nw * fig.BoundingBox.Width);
                double ptH = Math.Max(1.0, nh * fig.BoundingBox.Height);
                var ptBox = new BoundingBox(ptX, ptY, ptW, ptH).ClampToPage(page.WidthPts, page.HeightPts, 1, 1, 1, 1);

                boxes.Add(new OcrDetectedBoxDto(
                    idx++,
                    txt,
                    ptBox,
                    Math.Round(nx, 4),
                    Math.Round(ny, 4),
                    Math.Round(nw, 4),
                    Math.Round(nh, 4)));
            }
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
