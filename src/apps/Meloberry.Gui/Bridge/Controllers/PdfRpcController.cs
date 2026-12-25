using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class PdfRpcController(
    IPdfFigureExtractionPort pdfPort,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWebMessageTransport transport,
    IngestPdfWithCacheHandler ingestPdfHandler,
    ExtractPdfFiguresHandler extractFiguresHandler,
    UninstallRuntimeHandler uninstallRuntimeHandler,
    GetModelInfoHandler getModelInfoHandler,
    SetModelHandler setModelHandler,
    SetModelThresholdHandler setModelThresholdHandler,
    ResetModelHandler resetModelHandler,
    GetPdfDefaultsHandler getDefaultsHandler,
    UpdatePdfDefaultsHandler updateDefaultsHandler,
    ResetPdfDefaultsHandler resetDefaultsHandler,
    GetTargetHandler getTargetHandler,
    LintDocumentHandler lintDocumentHandler,
    RenderPagesHandler renderPagesHandler,
    AddManualFigureHandler addManualFigureHandler,
    PatchTargetHandler patchTargetHandler,
    DeleteTargetHandler deleteTargetHandler,
    ListFigureMasksHandler listFigureMasksHandler,
    AutoMaskFigureLabelsHandler autoMaskFigureLabelsHandler,
    AddFigureMaskHandler addFigureMaskHandler,
    RemoveFigureMaskHandler removeFigureMaskHandler,
    ClearFigureMasksHandler clearFigureMasksHandler,
    MutateDraftHandler mutateDraftHandler,
    GetDraftHandler getDraftHandler,
    IAssetPreviewHost? assetPreviewHost = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "pdf.runtime.status",
        "pdf.runtime.install",
        "pdf.runtime.uninstall",
        "pdf.model.info",
        "pdf.model.set",
        "pdf.model.threshold",
        "pdf.model.reset",
        "pdf.config.get",
        "pdf.config.update",
        "pdf.config.reset",
        "pdf.cache.status",
        "pdf.cache.clear",
        "pdf.doc.ingest",
        "pdf.doc.get",
        "pdf.doc.check",
        "pdf.page.render",
        "pdf.figure.add",
        "pdf.figure.patch",
        "pdf.figure.delete",
        "pdf.figure.extract",
        "pdf.mask.list",
        "pdf.mask.auto",
        "pdf.mask.add",
        "pdf.mask.remove",
        "pdf.mask.clear",
        "pdf.workbench.applyToSpec"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "pdf.runtime.status":
            {
                var res = await pdfPort.GetRuntimeStatusAsync(cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { available = pdfPort.IsAvailable, status = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            case "pdf.runtime.install":
            {
                var provider = RpcParams.GetString(parameters, "provider") ?? "directml";
                var includeModel = RpcParams.GetBool(parameters, "includeModel", defaultValue: true);
                var force = RpcParams.GetBool(parameters, "force", defaultValue: false);
                var res = await pdfPort.EnsureRuntimeAsync(
                    provider,
                    includeModel,
                    force,
                    msg => transport.PostEvent("pdf.progress", new { stage = "runtime.install", message = msg }),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.runtime.uninstall":
            {
                var keepModel = RpcParams.GetBool(parameters, "keepModel", defaultValue: false);
                var res = await uninstallRuntimeHandler.HandleAsync(new UninstallRuntimeCommand(keepModel), cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.model.info":
                return RpcParams.Box(await getModelInfoHandler.HandleAsync(new GetModelInfoQuery(), cancellationToken));

            case "pdf.model.set":
            {
                var modelPath = RpcParams.GetString(parameters, "modelPath");
                if (string.IsNullOrWhiteSpace(modelPath)) return RpcParams.MissingParam("modelPath");
                var res = await setModelHandler.HandleAsync(
                    new SetModelCommand(
                        modelPath,
                        RpcParams.GetNullableDouble(parameters, "confidenceThreshold"),
                        RpcParams.GetNullableDouble(parameters, "iouThreshold"),
                        RpcParams.GetString(parameters, "role")),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.model.threshold":
            {
                var conf = RpcParams.GetNullableDouble(parameters, "confidenceThreshold");
                if (!conf.HasValue) return RpcParams.MissingParam("confidenceThreshold");
                var res = await setModelThresholdHandler.HandleAsync(
                    new SetModelThresholdCommand(
                        conf.Value,
                        RpcParams.GetNullableDouble(parameters, "iouThreshold"),
                        RpcParams.GetString(parameters, "role")),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.model.reset":
                return RpcParams.Box(await resetModelHandler.HandleAsync(
                    new ResetModelCommand(RpcParams.GetString(parameters, "role")),
                    cancellationToken));

            case "pdf.config.get":
                return RpcParams.Box(await getDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), cancellationToken));

            case "pdf.config.update":
            {
                var cmd = new UpdatePdfDefaultsCommand(
                    Format: RpcParams.GetString(parameters, "format"),
                    Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                    Quality: RpcParams.GetString(parameters, "quality"),
                    PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx"),
                    IncludeCaption: RpcParams.GetNullableBool(parameters, "includeCaption"),
                    IncludeMetadata: RpcParams.GetNullableBool(parameters, "includeMetadata"),
                    EmitManifest: RpcParams.GetNullableBool(parameters, "emitManifest"),
                    TightBounds: RpcParams.GetNullableBool(parameters, "tightBounds"),
                    ExtractContour: RpcParams.GetNullableBool(parameters, "extractContour"),
                    MaskStyle: RpcParams.GetString(parameters, "maskStyle"),
                    MaskColorHex: RpcParams.GetString(parameters, "maskColorHex"),
                    MaskMode: RpcParams.GetString(parameters, "maskMode"),
                    PreferPolygonMasks: RpcParams.GetNullableBool(parameters, "preferPolygonMasks"),
                    DefaultProvider: RpcParams.GetString(parameters, "defaultProvider"),
                    AutoInstallRuntime: RpcParams.GetNullableBool(parameters, "autoInstallRuntime"),
                    OfflineByDefault: RpcParams.GetNullableBool(parameters, "offlineByDefault"),
                    TextFormat: RpcParams.GetString(parameters, "textFormat"),
                    ExcludeHeadersFooters: RpcParams.GetNullableBool(parameters, "excludeHeadersFooters"),
                    DeHyphenate: RpcParams.GetNullableBool(parameters, "deHyphenate"),
                    NormalizeLigatures: RpcParams.GetNullableBool(parameters, "normalizeLigatures"),
                    TightLabelMasks: RpcParams.GetNullableBool(parameters, "tightLabelMasks"),
                    MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                    EmitCoords: RpcParams.GetNullableBool(parameters, "emitCoords"),
                    TableFormat: RpcParams.GetString(parameters, "tableFormat"),
                    SplitPanels: RpcParams.GetNullableBool(parameters, "splitPanels"),
                    PreserveVectors: RpcParams.GetNullableBool(parameters, "preserveVectors"));
                return RpcParams.Box(await updateDefaultsHandler.HandleAsync(cmd, cancellationToken));
            }

            case "pdf.config.reset":
                return RpcParams.Box(await resetDefaultsHandler.HandleAsync(new ResetPdfDefaultsCommand(), cancellationToken));

            case "pdf.cache.status":
                return RpcParams.Box(await pdfPort.GetCacheStatusAsync(cancellationToken));

            case "pdf.cache.clear":
                return RpcParams.Box(await pdfPort.ClearCacheAsync(cancellationToken));

            case "pdf.doc.ingest":
                return await HandleDocIngestAsync(parameters, cancellationToken);

            case "pdf.doc.get":
                return await HandleDocGetAsync(parameters, cancellationToken);

            case "pdf.doc.check":
            {
                var docId = RpcParams.GetString(parameters, "documentId");
                if (string.IsNullOrWhiteSpace(docId)) return RpcParams.MissingParam("documentId");
                return RpcParams.Box(await lintDocumentHandler.HandleAsync(new LintDocumentQuery(docId.Trim()), cancellationToken));
            }

            case "pdf.page.render":
                return await HandlePageRenderAsync(parameters, cancellationToken);

            case "pdf.figure.add":
                return await HandleFigureAddAsync(parameters, cancellationToken);

            case "pdf.figure.patch":
                return await HandleFigurePatchAsync(parameters, cancellationToken);

            case "pdf.figure.delete":
            {
                var figureId = RpcParams.GetString(parameters, "figureId") ?? RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                return RpcParams.Box(await deleteTargetHandler.HandleAsync(new DeleteTargetCommand(figureId.Trim()), cancellationToken));
            }

            case "pdf.figure.extract":
                return await HandleFigureExtractAsync(parameters, cancellationToken);

            case "pdf.mask.list":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                return RpcParams.Box(await listFigureMasksHandler.HandleAsync(new ListFigureMasksQuery(figureId.Trim()), cancellationToken));
            }

            case "pdf.mask.auto":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                var autoRes = await autoMaskFigureLabelsHandler.HandleAsync(
                    new AutoMaskFigureLabelsCommand(
                        figureId.Trim(),
                        MatchPatterns: RpcParams.GetString(parameters, "matchPatterns"),
                        Style: RpcParams.GetString(parameters, "style"),
                        ColorHex: RpcParams.GetString(parameters, "colorHex")),
                    cancellationToken);
                if (!autoRes.IsSuccess) return autoRes.Error!;
                var listRes = await listFigureMasksHandler.HandleAsync(new ListFigureMasksQuery(figureId.Trim()), cancellationToken);
                return Result<object?>.Success(new
                {
                    figureId = autoRes.Value.FigureId,
                    addedCount = autoRes.Value.AddedCount,
                    totalMasks = autoRes.Value.TotalMasks,
                    addedMasks = autoRes.Value.AddedMasks,
                    savedMasks = listRes.IsSuccess ? listRes.Value.SavedMasks : null,
                    detectedLabels = listRes.IsSuccess ? listRes.Value.DetectedLabels : null
                });
            }

            case "pdf.mask.add":
                return await HandleMaskAddAsync(parameters, cancellationToken);

            case "pdf.mask.remove":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                var maskIndex = RpcParams.GetNullableInt(parameters, "maskIndex");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                if (!maskIndex.HasValue) return RpcParams.MissingParam("maskIndex");
                return RpcParams.Box(await removeFigureMaskHandler.HandleAsync(
                    new RemoveFigureMaskCommand(figureId.Trim(), maskIndex.Value), cancellationToken));
            }

            case "pdf.mask.clear":
            {
                var figureId = RpcParams.GetString(parameters, "figureId");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                return RpcParams.Box(await clearFigureMasksHandler.HandleAsync(
                    new ClearFigureMasksCommand(figureId.Trim()), cancellationToken));
            }

            case "pdf.workbench.applytospec":
                return await HandleApplyToSpecAsync(parameters, cancellationToken);

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported PDF method '{method}'.", ErrorType.NotFound);
        }
    }

    private async Task<Result<object?>> HandleDocIngestAsync(JsonElement? parameters, CancellationToken ct)
    {
        var pdfPath = RpcParams.GetString(parameters, "pdfPath");
        if (string.IsNullOrWhiteSpace(pdfPath)) return RpcParams.MissingParam("pdfPath");

        var workspaceDir = RpcParams.GetString(parameters, "workspaceDirectory")
            ?? workingDirectoryProvider.GetCurrentDirectory();
        var confidenceOverride = RpcParams.GetNullableDouble(parameters, "confidenceOverride");
        var refresh = RpcParams.GetBool(parameters, "refresh");

        transport.PostEvent("pdf.progress", new { stage = "pdf.ingest", message = $"Analyzing '{Path.GetFileName(pdfPath)}'..." });
        var res = await ingestPdfHandler.HandleAsync(
            new IngestPdfWithCacheCommand(
                PdfPath: pdfPath,
                WorkspaceDirectory: workspaceDir,
                ConfidenceOverride: confidenceOverride,
                Refresh: refresh,
                OnProgress: p => transport.PostEvent("pdf.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent })),
            ct);

        if (!res.IsSuccess) return res.Error!;

        var summary = res.Value.Summary;
        var fullRes = await getTargetHandler.HandleAsync(new GetTargetQuery(summary.DocumentId, ViewMode.Full), ct);
        var lintRes = await lintDocumentHandler.HandleAsync(new LintDocumentQuery(summary.DocumentId), ct);

        transport.PostEvent("pdf.progress", new
        {
            stage = "pdf.ingest.completed",
            documentId = summary.DocumentId,
            figureCount = summary.FigureCount,
            fromVaultCache = res.Value.ReusedFromVaultCache
        });

        return Result<object?>.Success(new
        {
            documentId = summary.DocumentId,
            title = summary.Title,
            workspaceDirectory = summary.WorkspaceDirectory,
            storedPdfPath = summary.StoredPdfPath,
            pageCount = summary.PageCount,
            figureCount = summary.FigureCount,
            modelName = summary.ModelName,
            confidenceThreshold = summary.ConfidenceThreshold,
            inferenceEngine = summary.InferenceEngine,
            fromVaultCache = res.Value.ReusedFromVaultCache,
            vocab = summary.Vocab,
            anomalies = summary.Anomalies ?? (lintRes.IsSuccess
                ? lintRes.Value.Issues.Select(i => new PdfAnomalyDto(i.Code, i.Severity.ToString().ToLowerInvariant(), i.Message, null, null, string.IsNullOrWhiteSpace(i.EntityId) ? null : [i.EntityId])).ToList()
                : null),
            suspectPages = summary.SuspectPages ?? (lintRes.IsSuccess ? lintRes.Value.SuspectPages : null),
            pages = fullRes.IsSuccess ? fullRes.Value.Pages : null,
            figures = summary.Figures,
            fullFigures = fullRes.IsSuccess ? fullRes.Value.FullFigures : null
        });
    }

    private async Task<Result<object?>> HandleDocGetAsync(JsonElement? parameters, CancellationToken ct)
    {
        var address = RpcParams.GetString(parameters, "address")
            ?? RpcParams.GetString(parameters, "figureId")
            ?? RpcParams.GetString(parameters, "documentId");
        if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

        var viewRaw = (RpcParams.GetString(parameters, "view") ?? "full").Trim().ToLowerInvariant();
        var view = viewRaw switch
        {
            "outline" => ViewMode.Outline,
            "ids" => ViewMode.Ids,
            _ => ViewMode.Full
        };

        var res = await getTargetHandler.HandleAsync(
            new GetTargetQuery(
                address.Trim(),
                view,
                RpcParams.GetNullableInt(parameters, "pageNumber"),
                RpcParams.GetString(parameters, "category"),
                RpcParams.GetNullableDouble(parameters, "minConfidence")),
            ct);
        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandlePageRenderAsync(JsonElement? parameters, CancellationToken ct)
    {
        var docId = RpcParams.GetString(parameters, "documentId");
        if (string.IsNullOrWhiteSpace(docId)) return RpcParams.MissingParam("documentId");

        int pageNumber = RpcParams.GetNullableInt(parameters, "pageNumber") ?? 1;
        int dpi = Math.Clamp(RpcParams.GetNullableInt(parameters, "dpi") ?? 150, 72, 300);
        bool overlay = RpcParams.GetBool(parameters, "overlay", defaultValue: false);

        var res = await renderPagesHandler.HandleAsync(
            new RenderPagesCommand(docId.Trim(), PageNumber: pageNumber, RenderAll: false, Format: "png", Dpi: dpi, Overlay: overlay),
            ct);
        if (!res.IsSuccess) return res.Error!;

        var art = res.Value.Artifacts.FirstOrDefault();
        if (art is null)
            return new Error("Pdf.RenderEmpty", $"No rendered page artifact produced for page {pageNumber}.", ErrorType.Failure);

        var docInfoRes = await getTargetHandler.HandleAsync(new GetTargetQuery(docId.Trim(), ViewMode.Full), ct);
        var pageInfo = docInfoRes.IsSuccess ? docInfoRes.Value.Pages?.FirstOrDefault(p => p.PageNumber == pageNumber) : null;
        var previewUrl = assetPreviewHost?.BuildAssetUrl(art.OutputImagePath);

        return Result<object?>.Success(new
        {
            documentId = docId.Trim(),
            pageNumber = art.PageNumber,
            imagePath = art.OutputImagePath,
            previewUrl,
            dpi = art.Dpi,
            pixelWidth = art.PixelWidth,
            pixelHeight = art.PixelHeight,
            pageWidthPts = pageInfo?.WidthPts ?? (art.PixelWidth * 72.0 / Math.Max(1, art.Dpi)),
            pageHeightPts = pageInfo?.HeightPts ?? (art.PixelHeight * 72.0 / Math.Max(1, art.Dpi))
        });
    }

    private async Task<Result<object?>> HandleFigureAddAsync(JsonElement? parameters, CancellationToken ct)
    {
        var docId = RpcParams.GetString(parameters, "documentId");
        var pageNumber = RpcParams.GetNullableInt(parameters, "pageNumber");
        var x = RpcParams.GetNullableDouble(parameters, "x");
        var y = RpcParams.GetNullableDouble(parameters, "y");
        var w = RpcParams.GetNullableDouble(parameters, "width");
        var h = RpcParams.GetNullableDouble(parameters, "height");

        if (string.IsNullOrWhiteSpace(docId)) return RpcParams.MissingParam("documentId");
        if (!pageNumber.HasValue) return RpcParams.MissingParam("pageNumber");
        if (!x.HasValue || !y.HasValue || !w.HasValue || !h.HasValue)
            return new Error("Rpc.InvalidParams", "x, y, width, and height (in PDF points) are required.", ErrorType.Validation);

        var res = await addManualFigureHandler.HandleAsync(
            new AddManualFigureCommand(
                docId.Trim(),
                pageNumber.Value,
                x.Value,
                y.Value,
                w.Value,
                h.Value,
                Category: RpcParams.GetString(parameters, "category"),
                Caption: RpcParams.GetString(parameters, "caption"),
                Label: RpcParams.GetString(parameters, "label"),
                FigureNumber: RpcParams.GetString(parameters, "figureNumber")),
            ct);
        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandleFigurePatchAsync(JsonElement? parameters, CancellationToken ct)
    {
        var figureId = RpcParams.GetString(parameters, "figureId") ?? RpcParams.GetString(parameters, "address");
        if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");

        BoundingBox? box = null;
        var x = RpcParams.GetNullableDouble(parameters, "x");
        var y = RpcParams.GetNullableDouble(parameters, "y");
        var w = RpcParams.GetNullableDouble(parameters, "width");
        var h = RpcParams.GetNullableDouble(parameters, "height");
        if (x.HasValue && y.HasValue && w.HasValue && h.HasValue)
        {
            var boxRes = BoundingBox.Create(x.Value, y.Value, w.Value, h.Value);
            if (!boxRes.IsSuccess) return boxRes.Error!;
            box = boxRes.Value;
        }

        var res = await patchTargetHandler.HandleAsync(
            new PatchTargetCommand(
                Address: figureId.Trim(),
                BoundingBox: box,
                Caption: RpcParams.GetString(parameters, "caption"),
                Label: RpcParams.GetString(parameters, "label"),
                FigureNumber: RpcParams.GetString(parameters, "figureNumber"),
                Category: RpcParams.GetString(parameters, "category")),
            ct);
        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandleMaskAddAsync(JsonElement? parameters, CancellationToken ct)
    {
        var figureId = RpcParams.GetString(parameters, "figureId");
        if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");

        List<PdfPoint>? polygon = null;
        if (RpcParams.TryGetProperty(parameters, "polygon", out var polyEl) && polyEl.ValueKind == JsonValueKind.Array)
        {
            polygon = [];
            foreach (var ptEl in polyEl.EnumerateArray())
            {
                if (ptEl.ValueKind == JsonValueKind.Array && ptEl.GetArrayLength() >= 2 &&
                    ptEl[0].TryGetDouble(out double px) && ptEl[1].TryGetDouble(out double py))
                {
                    polygon.Add(new PdfPoint(px, py));
                }
                else if (ptEl.ValueKind == JsonValueKind.Object &&
                    ptEl.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out double ox) &&
                    ptEl.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out double oy))
                {
                    polygon.Add(new PdfPoint(ox, oy));
                }
            }
        }

        double x = RpcParams.GetNullableDouble(parameters, "x") ?? 0;
        double y = RpcParams.GetNullableDouble(parameters, "y") ?? 0;
        double w = RpcParams.GetNullableDouble(parameters, "width") ?? 0;
        double h = RpcParams.GetNullableDouble(parameters, "height") ?? 0;

        var res = await addFigureMaskHandler.HandleAsync(
            new AddFigureMaskCommand(
                Address: figureId.Trim(),
                X: x,
                Y: y,
                Width: w,
                Height: h,
                LabelText: RpcParams.GetString(parameters, "labelText") ?? RpcParams.GetString(parameters, "label"),
                Style: RpcParams.GetString(parameters, "style"),
                ColorHex: RpcParams.GetString(parameters, "colorHex"),
                Polygon: polygon is { Count: >= 3 } ? polygon : null),
            ct);
        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandleFigureExtractAsync(JsonElement? parameters, CancellationToken ct)
    {
        var target = RpcParams.GetString(parameters, "target") ?? RpcParams.GetString(parameters, "figureId");
        if (string.IsNullOrWhiteSpace(target)) return RpcParams.MissingParam("target");

        var explicitOutDir = RpcParams.GetString(parameters, "outputDirectory");
        if (string.IsNullOrWhiteSpace(explicitOutDir) && RpcParams.GetBool(parameters, "useTempOutput"))
        {
            explicitOutDir = Path.Combine(Path.GetTempPath(), "meloberry-pdf-preview", DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"));
        }

        var res = await extractFiguresHandler.HandleAsync(
            new ExtractPdfFiguresCommand(
                WorkspaceDirectory: RpcParams.GetString(parameters, "workspacePath") ?? workingDirectoryProvider.GetCurrentDirectory(),
                PdfPath: target.Trim(),
                Selectors: RpcParams.GetStringList(parameters, "selectors"),
                OutputSubdirectory: RpcParams.GetString(parameters, "outputSubdirectory"),
                Format: RpcParams.GetString(parameters, "format") ?? "png",
                IncludeCaption: RpcParams.GetBool(parameters, "includeCaption"),
                ObfuscateAllLabels: RpcParams.GetBool(parameters, "obfuscateAllLabels"),
                ConfidenceThreshold: RpcParams.GetNullableDouble(parameters, "confidenceThreshold"),
                Source: "gui",
                EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: false),
                SuppressSignal: !RpcParams.GetBool(parameters, "emitSignal", defaultValue: false),
                SignalDirectory: workingDirectoryProvider.GetCurrentDirectory(),
                ExplicitOutputDirectory: explicitOutDir,
                Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx"),
                ObfuscateLabelPatterns: RpcParams.GetString(parameters, "obfuscateLabelPatterns"),
                IgnoreSavedMasks: RpcParams.GetBool(parameters, "ignoreSavedMasks"),
                ObfuscateStyle: RpcParams.GetString(parameters, "obfuscateStyle"),
                ObfuscateColorHex: RpcParams.GetString(parameters, "obfuscateColorHex"),
                IncludeMetadata: RpcParams.GetBool(parameters, "includeMetadata", defaultValue: true),
                RetainDatabase: true,
                Offline: RpcParams.GetBool(parameters, "offline"),
                OnProgress: p => transport.PostEvent("pdf.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent }),
                DetectLabelsMetadataOnly: RpcParams.GetBool(parameters, "detectLabelsMetadataOnly"),
                SourcePdfPath: RpcParams.GetString(parameters, "sourcePdfPath"),
                TableFormat: RpcParams.GetString(parameters, "tableFormat"),
                EmitCoords: RpcParams.GetBool(parameters, "emitCoords"),
                TightLabelMasks: RpcParams.GetBool(parameters, "tightLabelMasks"),
                MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                SplitPanels: RpcParams.GetBool(parameters, "splitPanels"),
                PreserveVectors: RpcParams.GetBool(parameters, "preserveVectors")),
            ct);

        if (!res.IsSuccess) return res.Error!;

        var mapped = (res.Value.RawFigures ?? [])
            .Select(f => new
            {
                figure = f,
                previewUrl = !string.IsNullOrWhiteSpace(f.ImagePath) ? assetPreviewHost?.BuildAssetUrl(f.ImagePath) : null,
                markdownContent = !string.IsNullOrWhiteSpace(f.OutputMarkdownPath) && File.Exists(f.OutputMarkdownPath)
                    ? File.ReadAllText(f.OutputMarkdownPath)
                    : null
            })
            .ToList();

        return Result<object?>.Success(new
        {
            outputDirectory = res.Value.OutputDirectory,
            figures = res.Value.Figures,
            rawFigures = res.Value.RawFigures,
            previews = mapped
        });
    }

    private async Task<Result<object?>> HandleApplyToSpecAsync(JsonElement? parameters, CancellationToken ct)
    {
        var target = RpcParams.GetString(parameters, "figureId")
            ?? RpcParams.GetString(parameters, "target")
            ?? RpcParams.GetString(parameters, "documentId");
        if (string.IsNullOrWhiteSpace(target)) return RpcParams.MissingParam("figureId");

        var workspaceDir = RpcParams.GetString(parameters, "workspacePath") ?? workingDirectoryProvider.GetCurrentDirectory();
        var specTopic = (RpcParams.GetString(parameters, "specTopic") ?? "image").Trim().ToLowerInvariant();
        var componentId = RpcParams.GetString(parameters, "componentId");
        var specId = RpcParams.GetString(parameters, "specId");
        var preset = SpecExtractionPreset.ForSpecTopic(specTopic);

        bool obfuscateLabels = RpcParams.GetNullableBool(parameters, "obfuscateLabels") ?? preset.ObfuscateLabels;
        bool emitCoords = RpcParams.GetNullableBool(parameters, "emitCoords") ?? preset.EmitCoords;
        bool includeCaption = RpcParams.GetNullableBool(parameters, "includeCaption") ?? preset.IncludeCaptionInBitmap;
        bool detectLabelsOnly = !obfuscateLabels && (emitCoords || preset.DetectLabelsMetadataOnly);
        string tableFormat = RpcParams.GetString(parameters, "tableFormat")
            ?? ExtractionOptions.FormatTableFormat(preset.TableFormat);

        bool? explicitSavedMasksOnly = RpcParams.GetNullableBool(parameters, "useSavedMasksOnly");
        bool useSavedMasksOnly = explicitSavedMasksOnly ?? false;
        if (!explicitSavedMasksOnly.HasValue)
        {
            var detailRes = await getTargetHandler.HandleAsync(new GetTargetQuery(target.Trim(), ViewMode.Full), ct);
            if (detailRes.IsSuccess && detailRes.Value.Figure?.LabelMasks is { Count: > 0 })
                useSavedMasksOnly = true;
        }

        string? explicitOutDir = RpcParams.GetString(parameters, "outputDirectory");
        string? outputSubdir = string.IsNullOrWhiteSpace(explicitOutDir) ? (RpcParams.GetString(parameters, "outputSubdirectory") ?? "assets") : null;

        var extractRes = await extractFiguresHandler.HandleAsync(
            new ExtractPdfFiguresCommand(
                WorkspaceDirectory: workspaceDir,
                PdfPath: target.Trim(),
                Selectors: RpcParams.GetStringList(parameters, "selectors"),
                OutputSubdirectory: outputSubdir,
                Format: RpcParams.GetString(parameters, "format") ?? "png",
                IncludeCaption: includeCaption,
                ObfuscateAllLabels: obfuscateLabels,
                Source: "gui",
                EmitSignal: true,
                SuppressSignal: false,
                SignalDirectory: workspaceDir,
                ExplicitOutputDirectory: explicitOutDir,
                Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx"),
                ObfuscateStyle: RpcParams.GetString(parameters, "maskStyle"),
                ObfuscateColorHex: RpcParams.GetString(parameters, "maskColorHex"),
                IncludeMetadata: emitCoords || obfuscateLabels || detectLabelsOnly,
                RetainDatabase: true,
                DetectLabelsMetadataOnly: detectLabelsOnly,
                TableFormat: tableFormat,
                EmitCoords: emitCoords,
                TightLabelMasks: RpcParams.GetBool(parameters, "tightLabelMasks"),
                MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                SplitPanels: RpcParams.GetBool(parameters, "splitPanels"),
                PreserveVectors: RpcParams.GetBool(parameters, "preserveVectors"),
                UseSavedMasksOnly: useSavedMasksOnly),
            ct);
        if (!extractRes.IsSuccess) return extractRes.Error!;

        var artifact = extractRes.Value.Figures.FirstOrDefault();
        var rawArtifact = extractRes.Value.RawFigures?.FirstOrDefault();
        if (artifact is null || rawArtifact is null)
            return new Error("Pdf.ExtractEmpty", "No figure was extracted from the PDF.", ErrorType.Failure);

        // Optional proofread label overrides from workbench inline editor
        var customLabels = new Dictionary<int, string>();
        if (RpcParams.TryGetProperty(parameters, "labelOverrides", out var ovEl) && ovEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in ovEl.EnumerateObject())
            {
                if (int.TryParse(prop.Name, out int idx) && prop.Value.ValueKind == JsonValueKind.String)
                    customLabels[idx] = prop.Value.GetString() ?? string.Empty;
            }
        }

        // Start from existing spec data (if provided, or loaded from draft) so existing prompt/options are preserved
        JsonObject dataObj = new();
        if (RpcParams.TryGetProperty(parameters, "existingData", out var existingEl) && existingEl.ValueKind == JsonValueKind.Object)
        {
            dataObj = JsonNode.Parse(existingEl.GetRawText()) as JsonObject ?? new JsonObject();
        }
        else if (!string.IsNullOrWhiteSpace(componentId) && !string.IsNullOrWhiteSpace(specId))
        {
            var curDraftRes = await getDraftHandler.HandleAsync(new GetDraftQuery(workspaceDir), ct);
            var existingSpec = curDraftRes.IsSuccess
                ? (curDraftRes.Value.Draft.Components ?? [])
                    .FirstOrDefault(c => string.Equals(c.Id, componentId, StringComparison.Ordinal))
                    ?.OrderedItems?.FirstOrDefault(s => string.Equals(s.Id, specId, StringComparison.Ordinal))
                : null;
            if (existingSpec?.Content?.Data is { ValueKind: JsonValueKind.Object } savedData)
                dataObj = JsonNode.Parse(savedData.GetRawText()) as JsonObject ?? new JsonObject();
        }

        string relImagePath = artifact.ImagePath ?? string.Empty;
        var (cleanCaption, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(artifact.Caption);
        var (cleanLabel, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(artifact.Label);

        var mappingRes = ApplyPresetDataMapping(specTopic, dataObj, relImagePath, cleanCaption, cleanLabel, artifact.Masks, rawArtifact.OutputMarkdownPath, customLabels);
        if (!mappingRes.IsSuccess) return mappingRes.Error!;

        using var docJson = JsonDocument.Parse(dataObj.ToJsonString());
        JsonElement shapedData = docJson.RootElement.Clone();

        object? mutatedDraft = null;
        if (!string.IsNullOrWhiteSpace(componentId) && !string.IsNullOrWhiteSpace(specId))
        {
            var mutRes = await mutateDraftHandler.HandleAsync(
                new MutateDraftCommand(
                    Mutation: new DraftMutation.SetSpecContent(
                        ComponentId: componentId.Trim(),
                        SpecId: specId.Trim(),
                        ContentMode: BlueprintContentMode.Data,
                        Data: shapedData,
                        BodyFile: null),
                    WorkspacePath: workspaceDir,
                    EmitSignal: true,
                    Source: "gui"),
                ct);
            if (!mutRes.IsSuccess) return mutRes.Error!;
            mutatedDraft = mutRes.Value.Draft;
        }

        var previewUrl = !string.IsNullOrWhiteSpace(rawArtifact.ImagePath)
            ? assetPreviewHost?.BuildAssetUrl(rawArtifact.ImagePath)
            : null;

        return Result<object?>.Success(new
        {
            preset,
            specTopic,
            componentId,
            specId,
            imagePath = relImagePath,
            previewUrl,
            specData = shapedData,
            draft = mutatedDraft,
            artifact
        });
    }

    internal static Result ApplyPresetDataMapping(
        string specTopic,
        JsonObject dataObj,
        string relImagePath,
        string? cleanCaption,
        string? cleanLabel,
        IReadOnlyList<NormalizedMaskBoxDto>? masks,
        string? outputMarkdownPath,
        IReadOnlyDictionary<int, string>? customLabels = null)
    {
        var normalizedTopic = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedTopic == "table")
        {
            if (!string.IsNullOrWhiteSpace(outputMarkdownPath) && File.Exists(outputMarkdownPath))
            {
                var md = File.ReadAllText(outputMarkdownPath);
                if (TryParseGfmTable(md, out var headers, out var rows))
                {
                    if (!string.IsNullOrWhiteSpace(cleanCaption) || !string.IsNullOrWhiteSpace(cleanLabel))
                        dataObj["title"] = cleanCaption ?? cleanLabel;

                    var hdrArr = new JsonArray();
                    foreach (var h in headers) hdrArr.Add(h);
                    dataObj["headers"] = hdrArr;

                    var rowArr = new JsonArray();
                    foreach (var r in rows)
                    {
                        var cells = new JsonArray();
                        foreach (var c in r) cells.Add(c);
                        rowArr.Add(cells);
                    }
                    dataObj["rows"] = rowArr;
                    return Result.Success();
                }
            }

            return new Error(
                "Pdf.TableParseFailed",
                "No structured GFM Markdown table could be parsed from the selected PDF region.",
                ErrorType.Validation,
                Hint: "Select a figure with category 'table' containing selectable PDF text, or attach this crop as an 'image' spec instead.");
        }

        if (!string.IsNullOrWhiteSpace(relImagePath))
            dataObj["imagePath"] = relImagePath;

        if (normalizedTopic == "image")
        {
            if (!string.IsNullOrWhiteSpace(cleanCaption))
                dataObj["caption"] = cleanCaption;
            if (string.IsNullOrWhiteSpace(dataObj["alt"]?.GetValue<string>()) &&
                (!string.IsNullOrWhiteSpace(cleanCaption) || !string.IsNullOrWhiteSpace(cleanLabel)))
            {
                dataObj["alt"] = cleanCaption ?? cleanLabel;
            }
            return Result.Success();
        }

        if (normalizedTopic is "relabel" or "question-relabel")
        {
            if (masks is { Count: > 0 })
            {
                var boxesArr = new JsonArray();
                for (int i = 0; i < masks.Count; i++)
                {
                    var m = masks[i];
                    var rawLbl = customLabels is not null && customLabels.TryGetValue(m.Index, out var ov) && !string.IsNullOrWhiteSpace(ov)
                        ? ov.Trim()
                        : (PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).Text ?? $"Label {i + 1}");

                    boxesArr.Add(new JsonObject
                    {
                        ["label"] = rawLbl,
                        ["rect"] = new JsonArray(Math.Round(m.X, 4), Math.Round(m.Y, 4), Math.Round(m.Width, 4), Math.Round(m.Height, 4))
                    });
                }
                dataObj["boxes"] = boxesArr;
            }
            if (string.IsNullOrWhiteSpace(dataObj["prompt"]?.GetValue<string>()))
                dataObj["prompt"] = !string.IsNullOrWhiteSpace(cleanCaption)
                    ? $"Label the structures shown in {cleanCaption}."
                    : "Label the highlighted structures in the diagram.";
            return Result.Success();
        }

        if (normalizedTopic is "diagram-explore" or "diagram_explore")
        {
            if (masks is { Count: > 0 })
            {
                var hsArr = new JsonArray();
                for (int i = 0; i < masks.Count; i++)
                {
                    var m = masks[i];
                    var rawLbl = customLabels is not null && customLabels.TryGetValue(m.Index, out var ov) && !string.IsNullOrWhiteSpace(ov)
                        ? ov.Trim()
                        : (PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).Text ?? $"Region {i + 1}");

                    hsArr.Add(new JsonObject
                    {
                        ["label"] = rawLbl,
                        ["rect"] = new JsonArray(Math.Round(m.X, 4), Math.Round(m.Y, 4), Math.Round(m.Width, 4), Math.Round(m.Height, 4)),
                        ["note"] = $"Explain the role of {rawLbl}."
                    });
                }
                dataObj["hotspots"] = hsArr;
            }
            if (string.IsNullOrWhiteSpace(dataObj["title"]?.GetValue<string>()) &&
                (!string.IsNullOrWhiteSpace(cleanCaption) || !string.IsNullOrWhiteSpace(cleanLabel)))
            {
                dataObj["title"] = cleanCaption ?? cleanLabel;
            }
        }

        return Result.Success();
    }

    internal static bool TryParseGfmTable(string markdown, out List<string> headers, out List<List<string>> rows)
    {
        headers = [];
        rows = [];
        if (string.IsNullOrWhiteSpace(markdown))
            return false;

        var lines = markdown
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains('|'))
            .ToList();
        if (lines.Count < 2)
            return false;

        static List<string> SplitCells(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
            if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
            return trimmed.Split('|').Select(c => c.Trim()).ToList();
        }

        static bool IsSeparatorLine(string line)
        {
            var cells = SplitCells(line);
            return cells.Count > 0 && cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':' or ' '));
        }

        int sepIdx = -1;
        for (int i = 1; i < lines.Count; i++)
        {
            if (IsSeparatorLine(lines[i]))
            {
                sepIdx = i;
                break;
            }
        }
        if (sepIdx < 1)
            return false;

        headers = SplitCells(lines[sepIdx - 1]);
        if (headers.Count == 0)
            return false;

        for (int i = sepIdx + 1; i < lines.Count; i++)
        {
            if (IsSeparatorLine(lines[i])) continue;
            var cells = SplitCells(lines[i]);
            while (cells.Count < headers.Count) cells.Add(string.Empty);
            if (cells.Count > headers.Count) cells = cells.Take(headers.Count).ToList();
            rows.Add(cells);
        }

        return headers.Count > 0;
    }
}
