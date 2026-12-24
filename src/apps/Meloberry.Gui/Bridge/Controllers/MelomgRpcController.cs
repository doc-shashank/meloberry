using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class MelomgRpcController(
    IPdfFigureExtractionPort pdfPort,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWebMessageTransport transport,
    IngestPdfWithCacheHandler ingestPdfHandler,
    ExtractPdfFiguresHandler extractFiguresHandler,
    IMelomgControlPanelManager controlPanelManager) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "melomg.runtime.status",
        "melomg.runtime.install",
        "melomg.pdf.ingest",
        "melomg.pdf.extract",
        "melomg.figure.automask",
        "melomg.cache.status",
        "melomg.cache.clear",
        "melomg.config.get",
        "melomg.settings.open",
        "melomg.settings.close"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "melomg.runtime.status":
            {
                var res = await pdfPort.GetRuntimeStatusAsync(cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { available = pdfPort.IsAvailable, status = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            case "melomg.runtime.install":
            {
                var provider = RpcParams.GetString(parameters, "provider") ?? "directml";
                var includeModel = RpcParams.GetBool(parameters, "includeModel", defaultValue: true);

                var res = await pdfPort.EnsureRuntimeAsync(
                    provider,
                    includeModel,
                    msg => transport.PostEvent("melomg.progress", new { stage = "runtime.install", message = msg }),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.pdf.ingest":
            {
                var pdfPath = RpcParams.GetString(parameters, "pdfPath");
                if (string.IsNullOrWhiteSpace(pdfPath)) return RpcParams.MissingParam("pdfPath");

                var workspaceDir = RpcParams.GetString(parameters, "workspaceDirectory")
                    ?? workingDirectoryProvider.GetCurrentDirectory();
                var confidenceOverride = RpcParams.GetNullableDouble(parameters, "confidenceOverride");
                var refresh = RpcParams.GetBool(parameters, "refresh");

                transport.PostEvent("melomg.progress", new { stage = "pdf.ingest", message = $"Analyzing '{Path.GetFileName(pdfPath)}'..." });
                var res = await ingestPdfHandler.HandleAsync(
                    new IngestPdfWithCacheCommand(
                        PdfPath: pdfPath,
                        WorkspaceDirectory: workspaceDir,
                        ConfidenceOverride: confidenceOverride,
                        Refresh: refresh,
                        OnProgress: p => transport.PostEvent("melomg.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent })),
                    cancellationToken);
                if (res.IsSuccess)
                {
                    transport.PostEvent("melomg.progress", new
                    {
                        stage = "pdf.ingest.completed",
                        documentId = res.Value.Summary.DocumentId,
                        figureCount = res.Value.Summary.FigureCount,
                        fromVaultCache = res.Value.ReusedFromVaultCache
                    });
                    return Result<object?>.Success(res.Value.Summary);
                }
                return Result<object?>.Failure(res.Error!);
            }

            case "melomg.pdf.extract":
            {
                var target = RpcParams.GetString(parameters, "target");
                if (string.IsNullOrWhiteSpace(target)) return RpcParams.MissingParam("target");

                var explicitOutDir = RpcParams.GetString(parameters, "outputDirectory");
                if (string.IsNullOrWhiteSpace(explicitOutDir) && RpcParams.GetBool(parameters, "useTempOutput"))
                {
                    explicitOutDir = Path.Combine(Path.GetTempPath(), "meloberry-extractor", DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"));
                }

                var res = await extractFiguresHandler.HandleAsync(
                    new ExtractPdfFiguresCommand(
                        WorkspaceDirectory: workingDirectoryProvider.GetCurrentDirectory(),
                        PdfPath: target,
                        Selectors: RpcParams.GetStringList(parameters, "selectors"),
                        OutputSubdirectory: null,
                        Format: RpcParams.GetString(parameters, "format") ?? string.Empty,
                        IncludeCaption: RpcParams.GetBool(parameters, "includeCaption"),
                        ObfuscateAllLabels: RpcParams.GetBool(parameters, "obfuscateAllLabels"),
                        ConfidenceThreshold: RpcParams.GetNullableDouble(parameters, "confidenceThreshold"),
                        Source: "gui",
                        EmitSignal: true,
                        SuppressSignal: false,
                        SignalDirectory: workingDirectoryProvider.GetCurrentDirectory(),
                        ExplicitOutputDirectory: explicitOutDir,
                        Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                        PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx"),
                        ObfuscateLabelPatterns: RpcParams.GetString(parameters, "obfuscateLabelPatterns"),
                        IgnoreSavedMasks: RpcParams.GetBool(parameters, "ignoreSavedMasks"),
                        ObfuscateStyle: RpcParams.GetString(parameters, "obfuscateStyle"),
                        ObfuscateColorHex: RpcParams.GetString(parameters, "obfuscateColorHex"),
                        IncludeMetadata: RpcParams.GetBool(parameters, "includeMetadata", defaultValue: false),
                        RetainDatabase: RpcParams.GetBool(parameters, "retainDatabase", defaultValue: true),
                        Offline: RpcParams.GetBool(parameters, "offline"),
                        OnProgress: p => transport.PostEvent("melomg.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent }),
                        SourcePdfPath: RpcParams.GetString(parameters, "sourcePdfPath"),
                        TableFormat: RpcParams.GetString(parameters, "tableFormat"),
                        EmitCoords: RpcParams.GetBool(parameters, "emitCoords"),
                        TightLabelMasks: RpcParams.GetBool(parameters, "tightLabelMasks"),
                        MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                        SplitPanels: RpcParams.GetBool(parameters, "splitPanels"),
                        PreserveVectors: RpcParams.GetBool(parameters, "preserveVectors")),
                    cancellationToken);

                return res.IsSuccess
                    ? Result<object?>.Success(res.Value.RawFigures ?? [])
                    : Result<object?>.Failure(res.Error!);
            }

            case "melomg.figure.automask":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");

                int paddingPx = RpcParams.GetNullableInt(parameters, "paddingPx") ?? 6;
                int? dpi = RpcParams.GetNullableInt(parameters, "dpi");
                var res = dpi.HasValue
                    ? await pdfPort.AutoMaskFigureAsync(figureId, paddingPx, dpi, cancellationToken)
                    : await pdfPort.AutoMaskFigureAsync(figureId, paddingPx, cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.cache.status":
            {
                var res = await pdfPort.GetCacheStatusAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.cache.clear":
            {
                var res = await pdfPort.ClearCacheAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.config.get":
            {
                var res = await pdfPort.GetDefaultsAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.settings.open":
            {
                var res = await controlPanelManager.OpenAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.settings.close":
            {
                var res = await controlPanelManager.CloseAsync(cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { closed = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported MELOMG method '{method}'.", ErrorType.NotFound);
        }
    }
}
