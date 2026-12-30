using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class PdfRpcController(
    IPdfFigureExtractionPort pdfPort,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWebMessageTransport transport,
    IngestPdfWithCacheHandler ingestPdfHandler,
    ExtractPdfFiguresHandler extractFiguresHandler,
    UninstallRuntimeHandler uninstallRuntimeHandler,
    GetModelInfoHandler getModelInfoHandler,
    GetModelCatalogHandler getModelCatalogHandler,
    SelectCatalogModelHandler selectCatalogModelHandler,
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
    GetDocumentOutlineHandler getDocumentOutlineHandler,
    RunFigureOcrHandler runFigureOcrHandler,
    ExtractEquationLatexHandler extractEquationLatexHandler,
    ApplyPdfToSpecHandler applyPdfToSpecHandler,
    BatchApplyPdfItemsHandler batchApplyPdfItemsHandler,
    UnpackPdfToSessionHandler unpackPdfToSessionHandler,
    ResolvePdfCitationTargetHandler resolvePdfCitationTargetHandler,
    IAssetPreviewHost? assetPreviewHost = null,
    IStoragePathProvider? storagePathProvider = null,
    ApprovedAssetPathRegistry? approvedAssetPaths = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "pdf.runtime.status",
        "pdf.runtime.install",
        "pdf.runtime.uninstall",
        "pdf.model.info",
        "pdf.model.catalog",
        "pdf.model.selectCatalog",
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
        "pdf.doc.outline",
        "pdf.page.render",
        "pdf.figure.add",
        "pdf.figure.patch",
        "pdf.figure.delete",
        "pdf.figure.extract",
        "pdf.figure.ocr",
        "pdf.equation.extract",
        "pdf.mask.list",
        "pdf.mask.auto",
        "pdf.mask.add",
        "pdf.mask.remove",
        "pdf.mask.clear",
        "pdf.workbench.applyToSpec",
        "pdf.workbench.batchApplyToSpec",
        "pdf.workbench.unpackToSession",
        "pdf.citation.open"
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

            case "pdf.model.catalog":
                return RpcParams.Box(await getModelCatalogHandler.HandleAsync(new GetModelCatalogQuery(), cancellationToken));

            case "pdf.model.selectcatalog":
            {
                var catalogModelId = RpcParams.GetString(parameters, "catalogModelId") ?? RpcParams.GetString(parameters, "id");
                if (string.IsNullOrWhiteSpace(catalogModelId)) return RpcParams.MissingParam("catalogModelId");
                var res = await selectCatalogModelHandler.HandleAsync(
                    new SelectCatalogModelCommand(catalogModelId.Trim()),
                    msg => transport.PostEvent("pdf.progress", new { stage = "model.download", message = msg }),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.model.set":
            {
                var modelPath = RpcParams.GetString(parameters, "modelPath");
                if (string.IsNullOrWhiteSpace(modelPath)) return RpcParams.MissingParam("modelPath");
                var res = await setModelHandler.HandleAsync(
                    new SetModelCommand(
                        modelPath,
                        RpcParams.GetNullableDouble(parameters, "confidenceThreshold"),
                        RpcParams.GetNullableDouble(parameters, "iouThreshold")),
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
                        RpcParams.GetNullableDouble(parameters, "iouThreshold")),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pdf.model.reset":
                return RpcParams.Box(await resetModelHandler.HandleAsync(
                    new ResetModelCommand(),
                    cancellationToken));

            case "pdf.config.get":
            {
                var defaultsRes = await getDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), cancellationToken);
                if (!defaultsRes.IsSuccess)
                    return RpcParams.Box(defaultsRes);

                var payload = JsonSerializer.SerializeToNode(defaultsRes.Value, MeloberryJsonOptions.StrictCamelCase)?.AsObject()
                    ?? new JsonObject();
                var presetsObj = new JsonObject();
                foreach (var (key, preset) in SpecExtractionPreset.GetCanonicalCatalog())
                {
                    presetsObj[key] = new JsonObject
                    {
                        ["label"] = $"{preset.DisplayName} Preset",
                        ["summary"] = preset.Summary,
                        ["obfuscateLabels"] = preset.ObfuscateLabels,
                        ["emitCoords"] = preset.EmitCoords,
                        ["includeCaption"] = preset.IncludeCaptionInBitmap,
                        ["tableFormat"] = preset.TableFormat.ToString().ToLowerInvariant(),
                        ["preferredTargetField"] = preset.PreferredTargetField
                    };
                }
                payload["specPresets"] = presetsObj;
                return Result<object?>.Success(payload);
            }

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
            {
                var clearRes = await pdfPort.ClearCacheAsync(cancellationToken);
                if (clearRes.IsSuccess)
                    assetPreviewHost?.ClearRegisteredAssets(storagePathProvider?.PdfCacheDirectory);
                return RpcParams.Box(clearRes);
            }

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

            case "pdf.doc.outline":
            {
                var docId = RpcParams.GetString(parameters, "documentId") ?? RpcParams.GetString(parameters, "target");
                if (string.IsNullOrWhiteSpace(docId)) return RpcParams.MissingParam("documentId");
                return RpcParams.Box(await getDocumentOutlineHandler.HandleAsync(new GetDocumentOutlineQuery(docId.Trim()), cancellationToken));
            }

            case "pdf.figure.ocr":
            {
                var figureId = RpcParams.GetString(parameters, "figureId") ?? RpcParams.GetString(parameters, "target");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                bool saveAsMasks = RpcParams.GetBool(parameters, "saveAsMasks", defaultValue: false);
                int dpi = Math.Clamp(RpcParams.GetNullableInt(parameters, "dpi") ?? 240, 120, 400);
                return RpcParams.Box(await runFigureOcrHandler.HandleAsync(
                    new RunFigureOcrCommand(
                        figureId.Trim(),
                        SaveAsMasks: saveAsMasks,
                        Dpi: dpi,
                        Style: RpcParams.GetString(parameters, "style"),
                        ColorHex: RpcParams.GetString(parameters, "colorHex")),
                    cancellationToken));
            }

            case "pdf.equation.extract":
            {
                var figureId = RpcParams.GetString(parameters, "figureId") ?? RpcParams.GetString(parameters, "target");
                if (string.IsNullOrWhiteSpace(figureId)) return RpcParams.MissingParam("figureId");
                return RpcParams.Box(await extractEquationLatexHandler.HandleAsync(
                    new ExtractEquationLatexCommand(
                        figureId.Trim(),
                        PageNumber: RpcParams.GetNullableInt(parameters, "pageNumber")),
                    cancellationToken));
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

            case "pdf.workbench.batchapplytospec":
                return await HandleBatchApplyToSpecAsync(parameters, cancellationToken);

            case "pdf.workbench.unpacktosession":
                return await HandleUnpackToSessionAsync(parameters, cancellationToken);

            case "pdf.citation.open":
                return await HandleCitationOpenAsync(parameters, cancellationToken);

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
        var password = RpcParams.GetString(parameters, "password");

        transport.PostEvent("pdf.progress", new { stage = "pdf.ingest", message = $"Analyzing '{Path.GetFileName(pdfPath)}'..." });
        var res = await ingestPdfHandler.HandleAsync(
            new IngestPdfWithCacheCommand(
                PdfPath: pdfPath,
                WorkspaceDirectory: workspaceDir,
                ConfidenceOverride: confidenceOverride,
                Refresh: refresh,
                OnProgress: p => transport.PostEvent("pdf.progress", new { stage = p.Stage, message = p.Message, current = p.Current, total = p.Total, percent = p.Percent }),
                Password: password),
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
        bool hasPolygonProp = RpcParams.TryGetProperty(parameters, "polygon", out var polyEl) && polyEl.ValueKind != JsonValueKind.Null;
        if (hasPolygonProp)
        {
            if (polyEl.ValueKind != JsonValueKind.Array)
                return new Error("Rpc.InvalidParams", "Parameter 'polygon' must be an array of at least 3 points.", ErrorType.Validation);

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

            if (polygon.Count < 3)
                return new Error("Rpc.InvalidParams", "Parameter 'polygon' must contain at least 3 valid [x, y] points.", ErrorType.Validation);
        }

        double x = RpcParams.GetNullableDouble(parameters, "x") ?? 0;
        double y = RpcParams.GetNullableDouble(parameters, "y") ?? 0;
        double w = RpcParams.GetNullableDouble(parameters, "width") ?? 0;
        double h = RpcParams.GetNullableDouble(parameters, "height") ?? 0;

        if (polygon is null && (w <= 0 || h <= 0))
            return new Error("Rpc.InvalidParams", "Provide either a polygon with at least 3 points or positive 'width' and 'height' box dimensions.", ErrorType.Validation);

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
                Polygon: polygon),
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
            PruneExpiredTempPreviewDirs();
            explicitOutDir = Path.Combine(AssetPathConfinement.PdfPreviewTempRoot, DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"));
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

        if (!string.IsNullOrWhiteSpace(explicitOutDir))
            approvedAssetPaths?.ApproveDirectory(explicitOutDir);
        if (!string.IsNullOrWhiteSpace(res.Value.OutputDirectory))
            approvedAssetPaths?.ApproveDirectory(res.Value.OutputDirectory);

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

        Dictionary<int, string>? customLabels = null;
        if (RpcParams.TryGetProperty(parameters, "labelOverrides", out var ovEl) && ovEl.ValueKind == JsonValueKind.Object)
        {
            customLabels = new Dictionary<int, string>();
            foreach (var prop in ovEl.EnumerateObject())
            {
                if (int.TryParse(prop.Name, out int idx) && prop.Value.ValueKind == JsonValueKind.String)
                    customLabels[idx] = prop.Value.GetString() ?? string.Empty;
            }
        }

        JsonElement? existingData = null;
        if (RpcParams.TryGetProperty(parameters, "existingData", out var existingEl) && existingEl.ValueKind == JsonValueKind.Object)
            existingData = existingEl.Clone();

        var res = await applyPdfToSpecHandler.HandleAsync(
            new ApplyPdfToSpecCommand(
                Target: target.Trim(),
                WorkspaceDirectory: workspaceDir,
                SpecTopic: RpcParams.GetString(parameters, "specTopic") ?? "image",
                ComponentId: RpcParams.GetString(parameters, "componentId"),
                SpecId: RpcParams.GetString(parameters, "specId"),
                Selectors: RpcParams.GetStringList(parameters, "selectors"),
                OutputDirectory: RpcParams.GetString(parameters, "outputDirectory"),
                OutputSubdirectory: RpcParams.GetString(parameters, "outputSubdirectory") ?? "assets",
                Format: RpcParams.GetString(parameters, "format") ?? "png",
                Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                PaddingPx: RpcParams.GetNullableInt(parameters, "paddingPx"),
                IncludeCaption: RpcParams.GetNullableBool(parameters, "includeCaption"),
                ObfuscateLabels: RpcParams.GetNullableBool(parameters, "obfuscateLabels"),
                EmitCoords: RpcParams.GetNullableBool(parameters, "emitCoords"),
                TableFormat: RpcParams.GetString(parameters, "tableFormat"),
                MaskStyle: RpcParams.GetString(parameters, "maskStyle"),
                MaskColorHex: RpcParams.GetString(parameters, "maskColorHex"),
                TightLabelMasks: RpcParams.GetBool(parameters, "tightLabelMasks"),
                MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                SplitPanels: RpcParams.GetBool(parameters, "splitPanels"),
                PreserveVectors: RpcParams.GetBool(parameters, "preserveVectors"),
                UseSavedMasksOnly: RpcParams.GetNullableBool(parameters, "useSavedMasksOnly"),
                LabelOverrides: customLabels,
                ExistingData: existingData,
                EquationLatex: RpcParams.GetString(parameters, "equationLatex"),
                PreferEquationImage: RpcParams.GetBool(parameters, "preferEquationImage"),
                Source: "gui"),
            ct);

        if (!res.IsSuccess) return res.Error!;

        var val = res.Value;
        var previewUrl = !string.IsNullOrWhiteSpace(val.RawImagePath)
            ? assetPreviewHost?.BuildAssetUrl(val.RawImagePath)
            : null;

        return Result<object?>.Success(new
        {
            preset = val.Preset,
            specTopic = val.SpecTopic,
            componentId = val.ComponentId,
            specId = val.SpecId,
            imagePath = val.ImagePath,
            previewUrl,
            specData = val.SpecData,
            session = val.Draft,
            artifact = val.Artifact
        });
    }

    private async Task<Result<object?>> HandleBatchApplyToSpecAsync(JsonElement? parameters, CancellationToken ct)
    {
        var workspaceDir = RpcParams.GetString(parameters, "workspacePath") ?? workingDirectoryProvider.GetCurrentDirectory();
        if (!RpcParams.TryGetProperty(parameters, "items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
            return RpcParams.MissingParam("items");

        var items = new List<BatchPdfQueueItem>();
        int idx = 0;
        foreach (var itemEl in itemsEl.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object)
                return new Error("Rpc.InvalidParams", $"items[{idx}] must be a JSON object.", ErrorType.Validation);
            var figId = RpcParams.GetString(itemEl, "figureId") ?? RpcParams.GetString(itemEl, "target");
            if (string.IsNullOrWhiteSpace(figId))
                return new Error("Rpc.InvalidParams", $"items[{idx}] requires a non-empty 'figureId' or 'target'.", ErrorType.Validation);

            Dictionary<int, string>? itemOverrides = null;
            if (RpcParams.TryGetProperty(itemEl, "labelOverrides", out var ovEl) && ovEl.ValueKind == JsonValueKind.Object)
            {
                itemOverrides = new Dictionary<int, string>();
                foreach (var prop in ovEl.EnumerateObject())
                {
                    if (int.TryParse(prop.Name, out int ovIdx) && prop.Value.ValueKind == JsonValueKind.String)
                        itemOverrides[ovIdx] = prop.Value.GetString() ?? string.Empty;
                }
            }

            items.Add(new BatchPdfQueueItem(
                FigureId: figId.Trim(),
                SpecTopic: RpcParams.GetString(itemEl, "specTopic") ?? "image",
                TargetComponentId: RpcParams.GetString(itemEl, "componentId"),
                EquationLatex: RpcParams.GetString(itemEl, "equationLatex"),
                PreferEquationImage: RpcParams.GetBool(itemEl, "preferEquationImage"),
                LabelOverrides: itemOverrides));
            idx++;
        }

        if (items.Count == 0)
            return new Error("Rpc.InvalidParams", "Parameter 'items' must contain at least one queue entry.", ErrorType.Validation);

        var res = await batchApplyPdfItemsHandler.HandleAsync(
            new BatchApplyPdfItemsCommand(
                WorkspaceDirectory: workspaceDir,
                Items: items,
                DefaultArticleComponentId: RpcParams.GetString(parameters, "defaultArticleComponentId"),
                DefaultQuizComponentId: RpcParams.GetString(parameters, "defaultQuizComponentId"),
                Format: RpcParams.GetString(parameters, "format") ?? "png",
                Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                Source: "gui",
                OutputSubdirectory: RpcParams.GetString(parameters, "outputSubdirectory"),
                ObfuscateLabels: RpcParams.GetNullableBool(parameters, "obfuscateLabels"),
                EmitCoords: RpcParams.GetNullableBool(parameters, "emitCoords"),
                IncludeCaption: RpcParams.GetNullableBool(parameters, "includeCaption"),
                TightLabelMasks: RpcParams.GetBool(parameters, "tightLabelMasks"),
                MaskPaddingPx: RpcParams.GetNullableInt(parameters, "maskPaddingPx"),
                MaskStyle: RpcParams.GetString(parameters, "maskStyle"),
                MaskColorHex: RpcParams.GetString(parameters, "maskColorHex"),
                SplitPanels: RpcParams.GetBool(parameters, "splitPanels"),
                PreserveVectors: RpcParams.GetBool(parameters, "preserveVectors"),
                TableFormat: RpcParams.GetString(parameters, "tableFormat")),
            ct);

        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandleUnpackToSessionAsync(JsonElement? parameters, CancellationToken ct)
    {
        var target = RpcParams.GetString(parameters, "documentId") ?? RpcParams.GetString(parameters, "target");
        if (string.IsNullOrWhiteSpace(target)) return RpcParams.MissingParam("documentId");

        var workspaceDir = RpcParams.GetString(parameters, "workspacePath") ?? workingDirectoryProvider.GetCurrentDirectory();

        List<UnpackSectionSelection>? sections = null;
        if (RpcParams.TryGetProperty(parameters, "sections", out var secEl) && secEl.ValueKind == JsonValueKind.Array)
        {
            sections = [];
            foreach (var item in secEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                int startPage = RpcParams.GetNullableInt(item, "startPage") ?? 1;
                int endPage = RpcParams.GetNullableInt(item, "endPage") ?? startPage;
                string title = RpcParams.GetString(item, "title") ?? $"Pages {startPage}-{endPage}";
                sections.Add(new UnpackSectionSelection(title, startPage, endPage));
            }
        }

        var res = await unpackPdfToSessionHandler.HandleAsync(
            new UnpackPdfToSessionCommand(
                Target: target.Trim(),
                WorkspaceDirectory: workspaceDir,
                Sections: sections,
                IncludeText: RpcParams.GetBool(parameters, "includeText", defaultValue: true),
                IncludeFigures: RpcParams.GetBool(parameters, "includeFigures", defaultValue: true),
                IncludeTables: RpcParams.GetBool(parameters, "includeTables", defaultValue: true),
                IncludeEquations: RpcParams.GetBool(parameters, "includeEquations", defaultValue: true),
                Format: RpcParams.GetString(parameters, "format") ?? "png",
                Dpi: RpcParams.GetNullableInt(parameters, "dpi"),
                Source: "gui"),
            ct);

        return RpcParams.Box(res);
    }

    private async Task<Result<object?>> HandleCitationOpenAsync(JsonElement? parameters, CancellationToken ct)
    {
        var pageNumber = RpcParams.GetNullableInt(parameters, "pageNumber") ?? 0;
        if (pageNumber < 1) return RpcParams.MissingParam("pageNumber");

        double[]? region = null;
        if (RpcParams.TryGetProperty(parameters, "region", out var regEl) &&
            regEl.ValueKind == JsonValueKind.Array &&
            regEl.GetArrayLength() == 4)
        {
            var arr = new double[4];
            int idx = 0;
            bool ok = true;
            foreach (var el in regEl.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out arr[idx++]))
                {
                    ok = false;
                    break;
                }
            }
            if (ok) region = arr;
        }

        var res = await resolvePdfCitationTargetHandler.HandleAsync(
            new ResolvePdfCitationQuery(
                PageNumber: pageNumber,
                DocumentId: RpcParams.GetString(parameters, "documentId"),
                SourcePath: RpcParams.GetString(parameters, "sourcePath"),
                FigureId: RpcParams.GetString(parameters, "figureId"),
                Region: region),
            ct);

        return RpcParams.Box(res);
    }

    private static void PruneExpiredTempPreviewDirs()
    {
        try
        {
            var root = AssetPathConfinement.PdfPreviewTempRoot;
            if (!Directory.Exists(root)) return;

            var cutoffUtc = DateTime.UtcNow.AddHours(-2);
            var dirs = new DirectoryInfo(root)
                .GetDirectories()
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .ToList();

            for (int i = 0; i < dirs.Count; i++)
            {
                if (i >= 24 || dirs[i].LastWriteTimeUtc < cutoffUtc)
                {
                    try { dirs[i].Delete(recursive: true); } catch { }
                }
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}