using Meloberry.Application.Abstractions;
using Melomg.Application.Abstractions;
using Melomg.Application.Addressing;
using Melomg.Application.UseCases.Documents;
using Melomg.Application.UseCases.Extraction;
using Melomg.Application.UseCases.Figures;
using Melomg.Application.UseCases.Models;
using Melomg.Domain.Documents;
using MeloberryError = Meloberry.Domain.Common.Error;
using MeloberryErrorType = Meloberry.Domain.Common.ErrorType;
using MelomgError = Melomg.Domain.Common.Error;
using MelomgErrorType = Melomg.Domain.Common.ErrorType;

namespace Meloberry.Integrations.Melomg;

public sealed class MelomgPdfFigureExtractionAdapter(
    GetRuntimeStatusHandler getRuntimeStatusHandler,
    InstallRuntimeHandler installRuntimeHandler,
    IngestPdfHandler ingestPdfHandler,
    ExtractFiguresHandler extractFiguresHandler,
    AutoMaskFigureLabelsHandler autoMaskFigureLabelsHandler,
    AddressResolver addressResolver) : IPdfFigureExtractionPort
{
    public bool IsAvailable => true;

    public async Task<Meloberry.Domain.Common.Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default)
    {
        var result = await getRuntimeStatusHandler.HandleAsync(new GetRuntimeStatusQuery(), ct);
        return result.IsSuccess
            ? Meloberry.Domain.Common.Result<PdfRuntimeStatusDto>.Success(MapRuntimeStatus(result.Value))
            : MapError(result.Error!);
    }

    public async Task<Meloberry.Domain.Common.Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(
        string provider,
        bool includeModel,
        Action<string>? onProgress,
        CancellationToken ct = default)
    {
        var result = await installRuntimeHandler.HandleAsync(
            new InstallRuntimeCommand(
                Provider: string.IsNullOrWhiteSpace(provider) ? "directml" : provider,
                IncludeModel: includeModel),
            onProgress,
            ct);

        return result.IsSuccess
            ? Meloberry.Domain.Common.Result<PdfRuntimeStatusDto>.Success(MapRuntimeStatus(result.Value))
            : MapError(result.Error!);
    }

    public async Task<Meloberry.Domain.Common.Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride = null,
        CancellationToken ct = default)
    {
        var command = new IngestPdfCommand(
            TargetPath: pdfPath,
            OutputDirectory: string.IsNullOrWhiteSpace(workspaceDirectory) ? null : workspaceDirectory,
            ConfidenceThreshold: confidenceOverride,
            RetainDatabase: true);

        var result = await ingestPdfHandler.HandleAsync(command, ct);
        if (!result.IsSuccess)
            return MapError(result.Error!);

        var r = result.Value;
        var figures = r.Figures is null
            ? Array.Empty<PdfDocumentFigureOutlineDto>()
            : r.Figures
                .Select(f => new PdfDocumentFigureOutlineDto(
                    f.I,
                    f.Id,
                    f.Num,
                    f.Page,
                    f.Category,
                    f.Label,
                    f.Caption))
                .ToArray();

        return new PdfDocumentSummaryDto(
            r.Id,
            r.Title,
            r.WorkspaceDirectory,
            r.StoredPdfPath,
            r.Pages,
            r.FigureCount,
            r.ModelName,
            r.ConfidenceThreshold,
            r.InferenceEngine,
            figures);
    }

    public async Task<Meloberry.Domain.Common.Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
        PdfExtractRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var command = new ExtractFiguresCommand(
            Target: request.Target,
            Selectors: request.Selectors,
            OutputDirectory: request.OutputDirectory,
            Format: request.Format,
            Dpi: request.Dpi,
            PaddingPx: request.PaddingPx,
            IncludeCaption: request.IncludeCaption,
            ObfuscateAllLabels: request.ObfuscateAllLabels,
            ObfuscateLabelPatterns: request.ObfuscateLabelPatterns,
            IgnoreSavedMasks: request.IgnoreSavedMasks,
            ObfuscateStyle: request.ObfuscateStyle,
            ObfuscateColorHex: request.ObfuscateColorHex,
            IncludeMetadata: request.IncludeMetadata,
            RetainDatabase: request.RetainDatabase,
            Offline: request.Offline,
            ConfidenceThreshold: request.ConfidenceThreshold);

        var result = await extractFiguresHandler.HandleAsync(command, ct);
        if (!result.IsSuccess)
            return MapError(result.Error!);

        var artifacts = result.Value.Artifacts ?? [];
        var extracted = new List<PdfExtractedFigureDto>(artifacts.Count);
        foreach (var artifact in artifacts)
        {
            var masks = artifact.AppliedMasks
                .Select(m => MelomgMaskNormalizer.NormalizeAppliedMask(m, artifact.PixelWidth, artifact.PixelHeight))
                .ToList();

            extracted.Add(new PdfExtractedFigureDto(
                artifact.FigureId,
                artifact.PageNumber,
                artifact.OutputImagePath,
                artifact.PixelWidth,
                artifact.PixelHeight,
                artifact.Caption,
                artifact.Label,
                artifact.FigureNumber,
                masks));
        }

        return extracted;
    }

    public async Task<Meloberry.Domain.Common.Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        CancellationToken ct = default)
    {
        var autoResult = await autoMaskFigureLabelsHandler.HandleAsync(
            new AutoMaskFigureLabelsCommand(figureId),
            ct);
        if (!autoResult.IsSuccess)
            return MapError(autoResult.Error!);

        var ownerRes = await addressResolver.ResolveSingleFigureAsync(figureId, ct);
        if (!ownerRes.IsSuccess)
            return MapError(ownerRes.Error!);

        var figure = ownerRes.Value.Figure;
        var masks = figure.LabelMasks
            .Select(m => MelomgMaskNormalizer.NormalizePointMask(
                m.Index,
                m.BoundingBox,
                figure.BoundingBox,
                m.LabelText,
                FigureLabelMask.FormatStyle(m.Style)))
            .ToList();

        return masks;
    }

    private static PdfRuntimeStatusDto MapRuntimeStatus(OnnxRuntimeStatus status) =>
        new(
            status.IsInstalled,
            status.InstalledProvider,
            status.ActiveInferenceEngine,
            status.InstalledVersion,
            status.RuntimeDirectory,
            status.ActiveModelName,
            status.ActiveModelPath,
            status.PretrainedModelInstalled,
            status.PretrainedModelPath,
            status.TotalInstalledBytes,
            status.DiagnosticMessage);

    private static MeloberryError MapError(MelomgError error) =>
        new(
            error.Code,
            error.Description,
            error.Type switch
            {
                MelomgErrorType.Validation => MeloberryErrorType.Validation,
                MelomgErrorType.NotFound => MeloberryErrorType.NotFound,
                MelomgErrorType.Conflict => MeloberryErrorType.Conflict,
                _ => MeloberryErrorType.Failure
            },
            error.Path,
            error.Hint);
}
