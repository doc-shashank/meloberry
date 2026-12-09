using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class MelomgRpcController(
    IPdfFigureExtractionPort pdfPort,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWebMessageTransport transport,
    ExtractPdfFiguresHandler extractFiguresHandler,
    IMelomgControlPanelManager? controlPanelManager = null) : IRpcController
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
                var res = await pdfPort.IngestPdfAsync(
                    pdfPath,
                    workspaceDir,
                    confidenceOverride,
                    refresh,
                    p => transport.PostEvent("melomg.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent }),
                    cancellationToken);
                if (res.IsSuccess)
                {
                    transport.PostEvent("melomg.progress", new
                    {
                        stage = "pdf.ingest.completed",
                        documentId = res.Value.DocumentId,
                        figureCount = res.Value.FigureCount
                    });
                }
                return RpcParams.Box(res);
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
                        SourcePdfPath: RpcParams.GetString(parameters, "sourcePdfPath")),
                    cancellationToken);

                return res.IsSuccess
                    ? Result<object?>.Success(res.Value.RawFigures ?? [])
                    : Result<object?>.Failure(res.Error!);
            }

            case "melomg.figure.automask":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");

                var res = await pdfPort.AutoMaskFigureAsync(figureId, cancellationToken);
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
                if (controlPanelManager is null)
                    return new Error("PdfExtraction.Unavailable", "MELOMG Control Panel is not available in this host.", ErrorType.NotFound);
                var res = await controlPanelManager.OpenAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            case "melomg.settings.close":
            {
                if (controlPanelManager is null)
                    return Result<object?>.Success(new { closed = false });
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
