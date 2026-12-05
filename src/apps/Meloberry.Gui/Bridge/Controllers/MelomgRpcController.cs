using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class MelomgRpcController(
    IPdfFigureExtractionPort pdfPort,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWebMessageTransport transport,
    IBuildSignalWriter? signalWriter = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "melomg.runtime.status",
        "melomg.runtime.install",
        "melomg.pdf.ingest",
        "melomg.pdf.extract",
        "melomg.figure.automask",
        "melomg.cache.status",
        "melomg.cache.clear"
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

                transport.PostEvent("melomg.progress", new { stage = "pdf.ingest", message = $"Analyzing '{Path.GetFileName(pdfPath)}'..." });
                var res = await pdfPort.IngestPdfAsync(pdfPath, workspaceDir, confidenceOverride, cancellationToken);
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

                var request = new PdfExtractRequest(
                    Target: target,
                    Selectors: RpcParams.GetStringList(parameters, "selectors"),
                    OutputDirectory: RpcParams.GetString(parameters, "outputDirectory"),
                    Format: RpcParams.GetString(parameters, "format") ?? "png",
                    Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                    PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx") ?? 6,
                    IncludeCaption: RpcParams.GetBool(parameters, "includeCaption"),
                    ObfuscateAllLabels: RpcParams.GetBool(parameters, "obfuscateAllLabels"),
                    ObfuscateLabelPatterns: RpcParams.GetString(parameters, "obfuscateLabelPatterns"),
                    IgnoreSavedMasks: RpcParams.GetBool(parameters, "ignoreSavedMasks"),
                    ObfuscateStyle: RpcParams.GetString(parameters, "obfuscateStyle"),
                    ObfuscateColorHex: RpcParams.GetString(parameters, "obfuscateColorHex"),
                    IncludeMetadata: RpcParams.GetBool(parameters, "includeMetadata", defaultValue: false),
                    RetainDatabase: RpcParams.GetBool(
                        parameters,
                        "retainDatabase",
                        defaultValue: target.StartsWith("Doc_", StringComparison.OrdinalIgnoreCase) ||
                                      target.StartsWith("Fig_", StringComparison.OrdinalIgnoreCase)),
                    Offline: RpcParams.GetBool(parameters, "offline"),
                    ConfidenceThreshold: RpcParams.GetNullableDouble(parameters, "confidenceThreshold"));

                var res = await pdfPort.ExtractFiguresAsync(request, cancellationToken);
                if (res.IsSuccess && signalWriter is not null && res.Value.Count > 0)
                {
                    var activeWorkspace = workingDirectoryProvider.GetCurrentDirectory();
                    if (!string.IsNullOrWhiteSpace(activeWorkspace))
                    {
                        var normWs = Path.GetFullPath(activeWorkspace).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        var changedAssets = res.Value
                            .Select(f => f.ImagePath)
                            .Where(p => !string.IsNullOrWhiteSpace(p))
                            .Select(Path.GetFullPath)
                            .Where(p => p.StartsWith(normWs, StringComparison.OrdinalIgnoreCase))
                            .Select(p => Path.GetRelativePath(activeWorkspace, p).Replace('\\', '/'))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (changedAssets.Count > 0)
                        {
                            await signalWriter.WriteAssetsUpdatedSignalAsync(
                                new AssetsSignalRequest(
                                    WorkspacePath: activeWorkspace,
                                    ChangedRelativePaths: changedAssets,
                                    Source: "gui",
                                    SignalDirectory: activeWorkspace),
                                cancellationToken);
                        }
                    }
                }
                return RpcParams.Box(res);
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

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported MELOMG method '{method}'.", ErrorType.NotFound);
        }
    }
}
