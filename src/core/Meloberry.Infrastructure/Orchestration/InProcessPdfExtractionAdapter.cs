using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;

namespace Meloberry.Infrastructure.Orchestration;

/// <summary>
/// In-process adapter implementing <see cref="IPdfFigureExtractionPort"/> directly over the
/// native <c>Meloberry.Application.Pdf</c> vertical domain handlers with zero subprocess overhead.
/// </summary>
public sealed class InProcessPdfExtractionAdapter(
    GetRuntimeStatusHandler runtimeStatusHandler,
    InstallRuntimeHandler installRuntimeHandler,
    GetModelInfoHandler getModelInfoHandler,
    IngestPdfHandler ingestPdfHandler,
    GetTargetHandler getTargetHandler,
    ExtractFiguresHandler extractFiguresHandler,
    AutoMaskFigureLabelsHandler autoMaskHandler,
    GetCacheStatusHandler getCacheStatusHandler,
    ClearCacheHandler clearCacheHandler,
    ExtractTextHandler extractTextHandler,
    BundleDocumentHandler bundleDocumentHandler,
    GetPdfDefaultsHandler getDefaultsHandler,
    AddressResolver addressResolver) : IPdfFigureExtractionPort
{
    public bool IsAvailable => true;

    public async Task<string?> GetActiveModelNameAsync(CancellationToken ct = default)
    {
        var res = await getModelInfoHandler.HandleAsync(new GetModelInfoQuery(), ct);
        return res.IsSuccess ? res.Value.ModelName : null;
    }

    public async Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default)
    {
        var res = await runtimeStatusHandler.HandleAsync(new GetRuntimeStatusQuery(), ct);
        return res.IsSuccess ? MapRuntimeStatus(res.Value) : res.Error!;
    }

    public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(
        string provider,
        bool includeModel,
        Action<string>? onProgress,
        CancellationToken ct = default) =>
        EnsureRuntimeAsync(provider, includeModel, force: false, onProgress, ct);

    public async Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(
        string provider,
        bool includeModel,
        bool force,
        Action<string>? onProgress,
        CancellationToken ct = default)
    {
        var res = await installRuntimeHandler.HandleAsync(
            new InstallRuntimeCommand(Provider: provider, IncludeModel: includeModel, Force: force),
            onProgress,
            ct);
        return res.IsSuccess ? MapRuntimeStatus(res.Value) : res.Error!;
    }

    public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride = null,
        bool refresh = false,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default) =>
        IngestPdfAsync(pdfPath, workspaceDirectory, confidenceOverride, refresh, onProgress, password: null, ct);

    public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride,
        bool refresh,
        Action<PdfProgressDto>? onProgress,
        string? password,
        CancellationToken ct = default) =>
        IngestPdfAsync(pdfPath, workspaceDirectory, confidenceOverride, refresh, onProgress, password, offline: false, ct);

    public async Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride,
        bool refresh,
        Action<PdfProgressDto>? onProgress,
        string? password,
        bool offline,
        CancellationToken ct = default)
    {
        var defaultsRes = await getDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), ct);
        bool effectiveOffline = offline || (defaultsRes.IsSuccess && (defaultsRes.Value.OfflineByDefault || !defaultsRes.Value.AutoInstallRuntime));

        var res = await ingestPdfHandler.HandleAsync(
            new IngestPdfCommand(
                TargetPath: pdfPath,
                OutputDirectory: null,
                ProjectMode: false,
                Refresh: refresh,
                ConfidenceThreshold: confidenceOverride,
                Offline: effectiveOffline,
                RetainDatabase: true,
                OnProgress: onProgress is null
                    ? null
                    : (stage, msg, cur, tot, pct) => onProgress(new PdfProgressDto(stage, msg, cur, tot, pct)),
                Password: password),
            ct);

        if (!res.IsSuccess) return res.Error!;
        var v = res.Value;
        return new PdfDocumentSummaryDto(
            DocumentId: v.Id,
            Title: v.Title,
            WorkspaceDirectory: v.WorkspaceDirectory,
            StoredPdfPath: v.StoredPdfPath,
            PageCount: v.Pages,
            FigureCount: v.FigureCount,
            ModelName: v.ModelName,
            ConfidenceThreshold: v.ConfidenceThreshold,
            InferenceEngine: v.InferenceEngine,
            Figures: (v.Figures ?? []).Select(MapFigureOutline).ToList(),
            Vocab: MapVocab(v.Vocab),
            Anomalies: v.Anomalies?.Select(MapAnomaly).ToList(),
            SuspectPages: v.SuspectPages);
    }

    public async Task<Result<PdfDocumentSummaryDto>> GetDocumentSummaryAsync(
        string documentId,
        string? sourcePdfPath = null,
        CancellationToken ct = default)
    {
        var resolved = await addressResolver.ResolveTargetAsync(documentId, ct);
        if (resolved.IsSuccess)
        {
            var ctx = resolved.Value.DocumentContext;
            var doc = ctx.Document;
            return new PdfDocumentSummaryDto(
                DocumentId: doc.Id,
                Title: doc.Title,
                WorkspaceDirectory: ctx.StorageDirectory,
                StoredPdfPath: !string.IsNullOrWhiteSpace(sourcePdfPath) ? sourcePdfPath : doc.StoredPdfPath,
                PageCount: doc.PageCount,
                FigureCount: doc.Figures.Count,
                ModelName: doc.ModelName,
                ConfidenceThreshold: doc.ConfidenceThreshold,
                InferenceEngine: "cached",
                Figures: doc.Figures
                    .OrderBy(f => f.Index)
                    .Select(f => new PdfDocumentFigureOutlineDto(
                        Index: f.Index,
                        FigureId: f.Id,
                        FigureNumber: f.FigureNumber,
                        PageNumber: f.PageNumber,
                        Category: f.Category.ToString().ToLowerInvariant(),
                        Label: f.Label,
                        Caption: f.Caption))
                    .ToList(),
                Vocab: MapVocab(DocumentVocabularyDto.FromDomain(doc.Vocabulary)));
        }

        var res = await getTargetHandler.HandleAsync(new GetTargetQuery(documentId, ViewMode.Outline), ct);
        if (!res.IsSuccess) return res.Error!;
        var v = res.Value;
        return new PdfDocumentSummaryDto(
            DocumentId: v.DocumentId,
            Title: v.Title ?? documentId,
            WorkspaceDirectory: v.StorageDirectory ?? string.Empty,
            StoredPdfPath: sourcePdfPath ?? string.Empty,
            PageCount: v.PageCount ?? 0,
            FigureCount: v.TotalFigures ?? (v.Figures?.Count ?? 0),
            ModelName: v.ModelName ?? string.Empty,
            ConfidenceThreshold: v.ConfidenceThreshold ?? 0.35,
            InferenceEngine: "cached",
            Figures: (v.Figures ?? []).Select(MapFigureOutline).ToList(),
            Vocab: v.Vocab is null ? null : MapVocab(v.Vocab));
    }

    public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
        PdfExtractRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        var defaultsRes = await getDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), ct);
        var defaults = defaultsRes.IsSuccess ? defaultsRes.Value : null;

        string format = !string.IsNullOrWhiteSpace(request.Format)
            ? request.Format.Trim().ToLowerInvariant()
            : (defaults?.Format ?? "png");
        int dpi = request.Dpi ?? defaults?.Dpi ?? ExtractionOptions.DefaultDpi;
        int paddingPx = request.PaddingPx ?? defaults?.PaddingPx ?? ExtractionOptions.DefaultPaddingPx;

        var cmd = new ExtractFiguresCommand(
            Target: request.Target,
            Selectors: request.Selectors,
            OutputDirectory: request.OutputDirectory,
            Format: format,
            Dpi: dpi,
            PaddingPx: paddingPx,
            IncludeCaption: request.IncludeCaption,
            ObfuscateAllLabels: request.ObfuscateAllLabels,
            ObfuscateLabelPatterns: request.ObfuscateLabelPatterns,
            IgnoreSavedMasks: request.IgnoreSavedMasks,
            ObfuscateStyle: request.ObfuscateStyle ?? defaults?.MaskStyle,
            ObfuscateColorHex: request.ObfuscateColorHex ?? defaults?.MaskColorHex,
            Quality: defaults?.Quality,
            IncludeMetadata: request.IncludeMetadata,
            RetainDatabase: request.RetainDatabase,
            Offline: request.Offline || (defaults is not null && (defaults.OfflineByDefault || !defaults.AutoInstallRuntime)),
            ConfidenceThreshold: request.ConfidenceThreshold,
            OnProgress: onProgress is null
                ? null
                : (stage, msg, cur, tot, pct) => onProgress(new PdfProgressDto(stage, msg, cur, tot, pct)),
            DetectLabelsOnly: request.DetectLabelsMetadataOnly,
            TightBounds: defaults?.TightBounds ?? false,
            ExtractContour: defaults?.ExtractContour ?? false,
            TableFormat: request.TableFormat ?? defaults?.TableFormat,
            EmitCoords: request.EmitCoords,
            TightLabelMasks: request.TightLabelMasks || (defaults?.TightLabelMasks ?? false),
            MaskPaddingPx: request.MaskPaddingPx ?? defaults?.MaskPaddingPx,
            SplitPanels: request.SplitPanels,
            PreserveVectors: request.PreserveVectors,
            UseSavedMasksOnly: request.UseSavedMasksOnly,
            UseOcrFallback: request.UseOcrFallback,
            ForceOcr: request.ForceOcr);

        var res = await extractFiguresHandler.HandleAsync(cmd, ct);
        if (!res.IsSuccess) return res.Error!;

        var figures = new List<PdfExtractedFigureDto>();
        foreach (var art in res.Value.Artifacts ?? [])
        {
            var masks = (art.AppliedMasks ?? [])
                .Select(m => new NormalizedMaskBoxDto(
                    Index: m.Index,
                    X: m.NormX,
                    Y: m.NormY,
                    Width: m.NormWidth,
                    Height: m.NormHeight,
                    LabelText: m.Text,
                    Style: m.Style,
                    Polygon: m.NormalizedPolygon?.Select(p => new[] { p.X, p.Y }).ToList()))
                .ToList();

            figures.Add(new PdfExtractedFigureDto(
                FigureId: art.FigureId,
                PageNumber: art.PageNumber,
                ImagePath: art.OutputImagePath ?? string.Empty,
                PixelWidth: art.PixelWidth,
                PixelHeight: art.PixelHeight,
                Caption: art.Caption,
                Label: art.Label,
                FigureNumber: art.FigureNumber,
                Masks: masks,
                Category: art.Category,
                OutputMarkdownPath: art.OutputMarkdownPath,
                CoordsJsonPath: art.CoordsJsonPath,
                VectorSvgPath: art.VectorSvgPath,
                ParentFigureId: art.ParentFigureId,
                PanelLabel: art.PanelLabel));
        }

        return figures;
    }

    public async Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx = 6,
        CancellationToken ct = default) =>
        await AutoMaskFigureAsync(figureId, paddingPx, dpi: null, ct);

    public async Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx,
        int? dpi,
        CancellationToken ct = default)
    {
        var autoRes = await autoMaskHandler.HandleAsync(new AutoMaskFigureLabelsCommand(figureId), ct);
        if (!autoRes.IsSuccess) return autoRes.Error!;

        var ownerRes = await addressResolver.ResolveSingleFigureAsync(figureId, ct);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var fig = ownerRes.Value.Figure;
        var page = ownerRes.Value.Document.GetPage(fig.PageNumber) ?? new PdfPageInfo(fig.PageNumber, 612, 792);
        int effectiveDpi = dpi ?? ExtractionOptions.DefaultDpi;
        var cropPx = fig.BoundingBox.ToPixelRect(effectiveDpi, paddingPx, page.WidthPts, page.HeightPts);
        double cropW = Math.Max(1, cropPx.PixelWidth);
        double cropH = Math.Max(1, cropPx.PixelHeight);
        double ptsToPx = effectiveDpi / 72.0;

        var normalized = new List<NormalizedMaskBoxDto>(fig.LabelMasks.Count);
        foreach (var mask in fig.LabelMasks)
        {
            double mx = Math.Clamp(((mask.BoundingBox.X * ptsToPx) - cropPx.PixelX) / cropW, 0, 1);
            double my = Math.Clamp(((mask.BoundingBox.Y * ptsToPx) - cropPx.PixelY) / cropH, 0, 1);
            double mw = Math.Clamp((mask.BoundingBox.Width * ptsToPx) / cropW, 0, 1 - mx);
            double mh = Math.Clamp((mask.BoundingBox.Height * ptsToPx) / cropH, 0, 1 - my);

            IReadOnlyList<double[]>? normPoly = null;
            if (mask.Polygon is { Points.Count: >= 3 })
            {
                normPoly = mask.Polygon.Points
                    .Select(pt => new[]
                    {
                        Math.Round(Math.Clamp(((pt.X * ptsToPx) - cropPx.PixelX) / cropW, 0, 1), 4),
                        Math.Round(Math.Clamp(((pt.Y * ptsToPx) - cropPx.PixelY) / cropH, 0, 1), 4)
                    })
                    .ToList();
            }

            normalized.Add(new NormalizedMaskBoxDto(
                Index: mask.Index,
                X: Math.Round(mx, 4),
                Y: Math.Round(my, 4),
                Width: Math.Round(mw, 4),
                Height: Math.Round(mh, 4),
                LabelText: mask.LabelText,
                Style: FigureLabelMask.FormatStyle(mask.Style),
                Polygon: normPoly));
        }

        return normalized;
    }

    public async Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default)
    {
        var res = await getCacheStatusHandler.HandleAsync(new GetCacheStatusQuery(), ct);
        if (!res.IsSuccess) return res.Error!;
        var v = res.Value;
        return new PdfCacheStatusDto(v.CachedDocumentCount, v.OrphanTempCount, v.StaleRegistryCount, v.TotalBytes, v.CacheDirectory);
    }

    public async Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default)
    {
        var res = await clearCacheHandler.HandleAsync(new ClearCacheCommand(), ct);
        if (!res.IsSuccess) return res.Error!;
        var v = res.Value;
        return new PdfCacheClearResultDto(v.RemovedDocuments, v.RemovedTempDirs, v.PrunedRegistryEntries, v.FreedBytes, v.CacheDirectory);
    }

    public async Task<Result<PdfExtractedTextDto>> ExtractTextAsync(
        string target,
        string? pages = null,
        string format = "markdown",
        bool includeCaptions = false,
        string? headingQuery = null,
        int? headingLevel = null,
        bool includeTables = true,
        CancellationToken ct = default)
    {
        var res = await extractTextHandler.HandleAsync(
            new ExtractTextCommand(
                Target: target,
                Pages: pages,
                Format: format,
                IncludeCaptions: includeCaptions,
                HeadingQuery: headingQuery,
                HeadingLevel: headingLevel,
                IncludeTables: includeTables),
            ct);
        if (!res.IsSuccess) return res.Error!;

        var v = res.Value;
        var blocks = v.Blocks?
            .Select(b => new PdfTextBlockDto(b.Index, b.PageNumber, b.Kind, b.HeadingLevel, b.Text, b.FontSize, b.IsBold, b.IsItalic))
            .ToList();

        return new PdfExtractedTextDto(
            DocumentId: v.DocumentId,
            SourcePdfPath: v.SourcePdfPath,
            PageCount: v.PageCount,
            Format: v.Format,
            BlockCount: v.BlockCount,
            HeadingCount: v.HeadingCount,
            ParagraphCount: v.ParagraphCount,
            FromCache: v.FromCache,
            Markdown: v.Markdown,
            Blocks: blocks);
    }

    public async Task<Result<PdfBundleResultDto>> BundleDocumentAsync(
        PdfBundleRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        var defaultsRes = await getDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), ct);
        var defaults = defaultsRes.IsSuccess ? defaultsRes.Value : null;

        var cmd = new BundleDocumentCommand(
            Target: request.Target,
            OutputDirectory: request.OutputDirectory,
            SplitMode: request.SplitMode,
            SplitLevel: request.SplitLevel,
            FolderThreshold: request.FolderThreshold,
            HeadingQuery: request.HeadingQuery,
            Pages: request.Pages,
            IncludeImages: request.IncludeImages,
            AssetLayout: request.AssetLayout,
            TableFormat: request.TableFormat,
            Format: request.Format,
            Dpi: request.Dpi,
            Quality: request.Quality,
            EmitCoords: request.EmitCoords,
            TightLabelMasks: request.TightLabelMasks,
            MaskPaddingPx: request.MaskPaddingPx,
            SplitPanels: request.SplitPanels,
            PreserveVectors: request.PreserveVectors,
            RetainDatabase: request.RetainDatabase,
            Offline: request.Offline || (defaults is not null && (defaults.OfflineByDefault || !defaults.AutoInstallRuntime)),
            OnProgress: onProgress is null
                ? null
                : (stage, msg, cur, tot, pct) => onProgress(new PdfProgressDto(stage, msg, cur, tot, pct)));

        var res = await bundleDocumentHandler.HandleAsync(cmd, ct);
        if (!res.IsSuccess) return res.Error!;

        var v = res.Value;
        var sections = v.Sections
            .Select(s => new PdfBundleSectionDto(
                Index: s.Index,
                Level: s.Level,
                Title: s.Title,
                Slug: s.Slug,
                IsFolder: s.IsFolder,
                ParentHeadings: s.ParentHeadings,
                StartPage: s.StartPage,
                EndPage: s.EndPage,
                ContentPath: s.ContentPath,
                FolderPath: s.FolderPath,
                BlockCount: s.BlockCount,
                Assets: s.Assets.Select(a => new PdfBundleAssetDto(
                    a.FigureId, a.Category, a.FigureNumber, a.PageNumber, a.Caption,
                    a.ImagePath, a.MarkdownPath, a.CoordsPath, a.VectorSvgPath,
                    a.ParentFigureId, a.PanelLabel)).ToList()))
            .ToList();

        return new PdfBundleResultDto(
            DocumentId: v.DocumentId,
            SourcePdfPath: v.SourcePdfPath,
            OutputDirectory: v.OutputDirectory,
            SplitMode: v.SplitMode,
            SplitLevel: v.SplitLevel,
            FolderThreshold: v.FolderThreshold,
            AssetLayout: v.AssetLayout,
            TableFormat: v.TableFormat,
            PageCount: v.PageCount,
            SectionCount: v.SectionCount,
            AssetCount: v.AssetCount,
            ManifestPath: v.ManifestPath,
            BulkAssetsDirectory: v.BulkAssetsDirectory,
            Sections: sections);
    }

    private static PdfRuntimeStatusDto MapRuntimeStatus(OnnxRuntimeStatus s) => new(
        IsInstalled: s.IsInstalled,
        InstalledProvider: s.InstalledProvider,
        ActiveInferenceEngine: s.ActiveInferenceEngine,
        InstalledVersion: s.InstalledVersion,
        RuntimeDirectory: s.RuntimeDirectory,
        ActiveModelName: s.ActiveModelName,
        ActiveModelPath: s.ActiveModelPath,
        PretrainedModelInstalled: s.PretrainedModelInstalled,
        PretrainedModelPath: s.PretrainedModelPath,
        TotalInstalledBytes: s.TotalInstalledBytes,
        DiagnosticMessage: s.DiagnosticMessage);

    private static PdfDocumentFigureOutlineDto MapFigureOutline(FigureOutlineDto f) => new(
        Index: f.I,
        FigureId: f.Id,
        FigureNumber: f.Num,
        PageNumber: f.Page,
        Category: f.Category,
        Label: f.Label,
        Caption: f.Caption);

    private static PdfVocabDto MapVocab(DocumentVocabularyDto v) => new(
        Primary: v.Primary,
        Prefixes: v.Prefixes,
        Style: v.Style,
        Numbered: v.Numbered,
        Unnumbered: v.Unnumbered);

    private static PdfAnomalyDto MapAnomaly(FigureAnomalyDto a) => new(
        Code: a.Code,
        Severity: a.Severity,
        Message: a.Message,
        ExpectedNumber: a.ExpectedNumber,
        SuspectPages: a.SuspectPages,
        FigureIds: a.FigureIds);
}
