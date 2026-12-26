using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Pdf.Analysis;

internal static class PdfAnalysisOrchestratorHelper
{
    public static async Task<Result<PdfIngestionAnalysis>> PrepareAndAnalyzePdfAsync(
        string fullPdfPath,
        string? modelPath,
        double? confidenceThreshold,
        bool offline,
        IOnnxRuntimeManager runtimeManager,
        IModelSettingsRepository modelSettings,
        IOnnxModelInspector modelInspector,
        IPdfIngestionEngine pdfEngine,
        IWorkingDirectoryProvider workingDirectoryProvider,
        Action<string, string, int?, int?, int?>? onProgress = null,
        CancellationToken cancellationToken = default,
        string? password = null)
    {
        var pdfCheck = ValidateSourcePdfBeforeInference(fullPdfPath, workingDirectoryProvider);
        if (!pdfCheck.IsSuccess) return pdfCheck.Error!;

        var deepPdfCheck = await pdfEngine.ValidatePdfForAnalysisAsync(fullPdfPath, password, cancellationToken);
        if (!deepPdfCheck.IsSuccess) return deepPdfCheck.Error!;

        var runtimeStatus = await runtimeManager.EnsureReadyForInferenceAsync(
            allowAutoInstall: !offline,
            onProgress: onProgress is null ? null : msg => onProgress("runtime", msg, null, null, null),
            requirePretrainedModel: string.IsNullOrWhiteSpace(modelPath),
            cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(modelPath))
            await RuntimeModelActivationHelper.TryPromotePretrainedModelAsync(modelSettings, modelInspector, workingDirectoryProvider, runtimeStatus, cancellationToken);

        var modelResult = await ModelResolutionHelper.ResolveEffectiveModelAsync(modelPath, confidenceThreshold, modelSettings, modelInspector, cancellationToken);
        if (!modelResult.IsSuccess) return modelResult.Error!;

        return await pdfEngine.AnalyzePdfAsync(fullPdfPath, modelResult.Value, confidenceThreshold, runtimeStatus, onProgress, cancellationToken, password);
    }

    private static Result ValidateSourcePdfBeforeInference(string fullPdfPath, IWorkingDirectoryProvider workingDirectoryProvider)
    {
        if (string.IsNullOrWhiteSpace(fullPdfPath))
            return new Error("Pdf.InvalidFile", "PDF file path cannot be empty.", ErrorType.Validation);

        if (workingDirectoryProvider.DirectoryExists(fullPdfPath))
            return new Error("Pdf.InvalidFile", $"Expected a PDF file path, but '{fullPdfPath}' is a directory.", ErrorType.Validation);

        if (!workingDirectoryProvider.FileExists(fullPdfPath))
            return new Error("Pdf.NotFound", $"PDF file '{fullPdfPath}' was not found.", ErrorType.NotFound);

        try
        {
            using var fs = new FileStream(fullPdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0)
                return new Error("Pdf.InvalidFile", $"PDF file '{fullPdfPath}' is empty.", ErrorType.Validation);

            Span<byte> header = stackalloc byte[5];
            int read = fs.Read(header);
            if (read < 5 ||
                header[0] != (byte)'%' ||
                header[1] != (byte)'P' ||
                header[2] != (byte)'D' ||
                header[3] != (byte)'F' ||
                header[4] != (byte)'-')
            {
                return new Error("Pdf.InvalidFile", $"File '{fullPdfPath}' does not have a valid '%PDF-' header.", ErrorType.Validation);
            }
        }
        catch (IOException ex)
        {
            return new Error("Pdf.InvalidFile", $"Cannot read PDF file '{fullPdfPath}': {ex.Message}", ErrorType.Validation);
        }

        return Result.Success();
    }

    public static Result PopulateFigures(PdfDocument document, IReadOnlyList<DetectedFigureCandidate> candidates, IIdGenerator idGenerator)
    {
        foreach (var c in candidates)
        {
            var addResult = document.AddFigure(
                idGenerator.NewFigureId(), c.PageNumber, c.Category, c.BoundingBox, c.Confidence,
                c.Caption, c.Label, c.Source, targetIndex: null, captionBoundingBox: c.CaptionBoundingBox,
                vocabPrefix: c.VocabPrefix, figureNumber: c.FigureNumber);
            if (!addResult.IsSuccess) return addResult.Error!;
        }
        return Result.Success();
    }
}
