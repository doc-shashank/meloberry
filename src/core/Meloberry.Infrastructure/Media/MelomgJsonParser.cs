using System.Text.Json;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Parses <c>melomg --json</c> response envelopes, stderr NDJSON progress lines, and structured DTOs.
/// </summary>
internal static class MelomgJsonParser
{
    public static Result<JsonElement> ParseMelomgEnvelope(string stdout, string stderr, int exitCode)
    {
        string? rawEnvelope = !string.IsNullOrWhiteSpace(stdout)
            ? stdout.Trim()
            : ExtractTrailingStderrEnvelope(stderr);

        if (string.IsNullOrWhiteSpace(rawEnvelope))
        {
            return new Error(
                "Melomg.EmptyOutput",
                $"melomg exited with code {exitCode} and produced no JSON output.",
                ErrorType.Failure);
        }

        try
        {
            using var doc = JsonDocument.Parse(rawEnvelope);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new Error("Melomg.UnexpectedResponse", $"Unexpected non-object JSON response from melomg (exit {exitCode}).", ErrorType.Failure);

            bool ok = TryGetProp(root, "success", out var succEl) && succEl.ValueKind == JsonValueKind.True;
            if (ok && TryGetProp(root, "data", out var dataEl))
                return dataEl.Clone();

            if (TryGetProp(root, "error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
            {
                var code = GetString(errEl, "code") ?? "Melomg.Error";
                var desc = GetString(errEl, "description") ?? $"melomg exited with code {exitCode}.";
                var rawType = GetString(errEl, "type") ?? string.Empty;
                var errType = rawType.ToLowerInvariant() switch
                {
                    "validation" => ErrorType.Validation,
                    "notfound" => ErrorType.NotFound,
                    "conflict" => ErrorType.Conflict,
                    _ => ErrorType.Failure
                };
                return new Error(code, desc, errType, GetString(errEl, "path"), GetString(errEl, "hint"));
            }

            return new Error("Melomg.UnexpectedResponse", $"Unexpected JSON envelope from melomg (exit {exitCode}).", ErrorType.Failure);
        }
        catch (JsonException ex)
        {
            return new Error("Melomg.InvalidJson", $"Failed to parse melomg JSON output: {ex.Message}", ErrorType.Failure);
        }
    }

    public static void TryForwardProgressLine(string? line, Action<PdfProgressDto>? onProgress)
    {
        if (onProgress is null || string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{')) return;
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (!TryGetProp(root, "type", out var typeEl) ||
                !string.Equals(typeEl.GetString(), "progress", StringComparison.OrdinalIgnoreCase))
                return;

            var stage = GetString(root, "stage") ?? "working";
            var message = GetString(root, "message") ?? stage;
            int? current = TryGetProp(root, "current", out var curEl) && curEl.ValueKind == JsonValueKind.Number ? curEl.GetInt32() : null;
            int? total = TryGetProp(root, "total", out var totEl) && totEl.ValueKind == JsonValueKind.Number ? totEl.GetInt32() : null;
            int? percent = TryGetProp(root, "percent", out var pctEl) && pctEl.ValueKind == JsonValueKind.Number ? pctEl.GetInt32() : null;
            onProgress(new PdfProgressDto(stage, message, current, total, percent));
        }
        catch
        {
            // Ignore non-JSON stderr diagnostic lines
        }
    }

    public static PdfRuntimeStatusDto ParseRuntimeStatus(JsonElement el) =>
        new(
            IsInstalled: GetBool(el, "isInstalled"),
            InstalledProvider: GetString(el, "installedProvider") ?? "none",
            ActiveInferenceEngine: GetString(el, "activeInferenceEngine") ?? "managed-fallback",
            InstalledVersion: GetString(el, "installedVersion"),
            RuntimeDirectory: GetString(el, "runtimeDirectory") ?? string.Empty,
            ActiveModelName: GetString(el, "activeModelName"),
            ActiveModelPath: GetString(el, "activeModelPath"),
            PretrainedModelInstalled: GetBool(el, "pretrainedModelInstalled"),
            PretrainedModelPath: GetString(el, "pretrainedModelPath") ?? string.Empty,
            TotalInstalledBytes: GetLong(el, "totalInstalledBytes"),
            DiagnosticMessage: GetString(el, "diagnosticMessage"));

    public static PdfDocumentSummaryDto ParseDocumentSummary(
        JsonElement data,
        string fallbackPdfPath,
        string fallbackWorkspaceDirectory)
    {
        var figures = ParseFigureOutlines(data);
        var vocab = ParseVocab(data);

        List<PdfAnomalyDto>? anomalies = null;
        if (TryGetProp(data, "anomalies", out var anomEl) && anomEl.ValueKind == JsonValueKind.Array)
        {
            anomalies = [];
            foreach (var a in anomEl.EnumerateArray())
            {
                var susp = new List<int>();
                if (TryGetProp(a, "suspectPages", out var spEl) && spEl.ValueKind == JsonValueKind.Array)
                    foreach (var n in spEl.EnumerateArray())
                        if (n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int pn)) susp.Add(pn);
                var fids = new List<string>();
                if (TryGetProp(a, "figureIds", out var fiEl) && fiEl.ValueKind == JsonValueKind.Array)
                    foreach (var s in fiEl.EnumerateArray())
                        if (s.ValueKind == JsonValueKind.String && s.GetString() is { } fs) fids.Add(fs);
                anomalies.Add(new PdfAnomalyDto(
                    Code: GetString(a, "code") ?? string.Empty,
                    Severity: GetString(a, "severity") ?? "warning",
                    Message: GetString(a, "message") ?? string.Empty,
                    ExpectedNumber: GetString(a, "expectedNumber"),
                    SuspectPages: susp.Count > 0 ? susp : null,
                    FigureIds: fids.Count > 0 ? fids : null));
            }
        }

        List<int>? suspectPages = null;
        if (TryGetProp(data, "suspectPages", out var suspPagesEl) && suspPagesEl.ValueKind == JsonValueKind.Array)
        {
            suspectPages = [];
            foreach (var n in suspPagesEl.EnumerateArray())
                if (n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int pn)) suspectPages.Add(pn);
        }

        string docId = GetString(data, "id") ?? GetString(data, "documentId") ?? string.Empty;
        int pageCount = GetInt(data, "pages");
        if (pageCount <= 0) pageCount = GetInt(data, "pageCount");
        int figureCount = GetInt(data, "figureCount");
        if (figureCount <= 0) figureCount = GetInt(data, "totalFigures");
        if (figureCount <= 0 && figures.Count > 0) figureCount = figures.Count;

        return new PdfDocumentSummaryDto(
            DocumentId: docId,
            Title: GetString(data, "title") ?? Path.GetFileNameWithoutExtension(fallbackPdfPath),
            WorkspaceDirectory: GetString(data, "workspaceDirectory") ?? GetString(data, "storageDirectory") ?? fallbackWorkspaceDirectory,
            StoredPdfPath: GetString(data, "storedPdfPath") ?? fallbackPdfPath,
            PageCount: pageCount,
            FigureCount: figureCount,
            ModelName: GetString(data, "modelName") ?? "builtin",
            ConfidenceThreshold: GetDouble(data, "confidenceThreshold"),
            InferenceEngine: GetString(data, "inferenceEngine") ?? "cached",
            Figures: figures,
            Vocab: vocab,
            Anomalies: anomalies,
            SuspectPages: suspectPages);
    }

    public static IReadOnlyList<PdfExtractedFigureDto> ParseExtractedFigures(JsonElement data)
    {
        var extracted = new List<PdfExtractedFigureDto>();
        if (!TryGetProp(data, "artifacts", out var artifactsEl) || artifactsEl.ValueKind != JsonValueKind.Array)
            return extracted;

        foreach (var art in artifactsEl.EnumerateArray())
        {
            int pxW = GetInt(art, "pixelWidth");
            int pxH = GetInt(art, "pixelHeight");
            var masks = new List<NormalizedMaskBoxDto>();
            if (TryGetProp(art, "appliedMasks", out var masksEl) && masksEl.ValueKind == JsonValueKind.Array && pxW > 0 && pxH > 0)
            {
                foreach (var m in masksEl.EnumerateArray())
                {
                    double nx = GetDouble(m, "normX");
                    double ny = GetDouble(m, "normY");
                    double nw = GetDouble(m, "normWidth");
                    double nh = GetDouble(m, "normHeight");
                    if (nw <= 0 || nh <= 0)
                    {
                        nx = Clamp01(GetDouble(m, "pixelX") / pxW);
                        ny = Clamp01(GetDouble(m, "pixelY") / pxH);
                        nw = Clamp01(Math.Min(1.0 - nx, GetDouble(m, "pixelWidth") / pxW));
                        nh = Clamp01(Math.Min(1.0 - ny, GetDouble(m, "pixelHeight") / pxH));
                    }
                    else
                    {
                        nx = Clamp01(nx);
                        ny = Clamp01(ny);
                        nw = Clamp01(Math.Min(1.0 - nx, nw));
                        nh = Clamp01(Math.Min(1.0 - ny, nh));
                    }

                    IReadOnlyList<double[]>? normPoly = null;
                    if (TryGetProp(m, "normalizedPolygon", out var polyEl) && polyEl.ValueKind == JsonValueKind.Array)
                    {
                        var pts = new List<double[]>();
                        foreach (var pt in polyEl.EnumerateArray())
                        {
                            if (pt.ValueKind == JsonValueKind.Object)
                                pts.Add([GetDouble(pt, "x"), GetDouble(pt, "y")]);
                        }
                        if (pts.Count >= 3)
                            normPoly = pts;
                    }

                    masks.Add(new NormalizedMaskBoxDto(
                        Index: GetInt(m, "index"),
                        X: nx,
                        Y: ny,
                        Width: nw,
                        Height: nh,
                        LabelText: GetString(m, "text"),
                        Style: GetString(m, "style") ?? "solid",
                        Polygon: normPoly));
                }
            }

            extracted.Add(new PdfExtractedFigureDto(
                FigureId: GetString(art, "figureId") ?? string.Empty,
                PageNumber: GetInt(art, "pageNumber"),
                ImagePath: GetString(art, "outputImagePath") ?? string.Empty,
                PixelWidth: pxW,
                PixelHeight: pxH,
                Caption: GetString(art, "caption"),
                Label: GetString(art, "label"),
                FigureNumber: GetString(art, "figureNumber"),
                Masks: masks,
                Category: GetString(art, "category"),
                OutputMarkdownPath: GetString(art, "outputMarkdownPath"),
                CoordsJsonPath: GetString(art, "coordsJsonPath"),
                VectorSvgPath: GetString(art, "vectorSvgPath"),
                ParentFigureId: GetString(art, "parentFigureId"),
                PanelLabel: GetString(art, "panelLabel")));
        }

        return extracted;
    }

    public static IReadOnlyList<NormalizedMaskBoxDto> ParseFigureMasksWithDpi(
        JsonElement figureRoot,
        int paddingPx,
        int effectiveDpi)
    {
        // `melomg get <figId> --view full` nests detail under `figure`, or directly at root.
        JsonElement fig = TryGetProp(figureRoot, "figure", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested
            : figureRoot;

        double fx = 0, fy = 0, fw = 0, fh = 0;
        if (TryGetProp(fig, "boundingBoxPts", out var fbox) && fbox.ValueKind == JsonValueKind.Object)
        {
            fx = GetDouble(fbox, "x");
            fy = GetDouble(fbox, "y");
            fw = GetDouble(fbox, "width");
            fh = GetDouble(fbox, "height");
        }

        double pageW = GetDouble(fig, "pageWidthPts");
        double pageH = GetDouble(fig, "pageHeightPts");
        double safeDpi = effectiveDpi is >= 36 and <= 1200 ? effectiveDpi : 150.0;

        if (paddingPx > 0 && fw > 0 && fh > 0)
        {
            double padPts = paddingPx * (72.0 / safeDpi);
            double left = Math.Max(0, fx - padPts);
            double top = Math.Max(0, fy - padPts);
            double right = pageW > 0 ? Math.Min(pageW, fx + fw + padPts) : fx + fw + padPts;
            double bottom = pageH > 0 ? Math.Min(pageH, fy + fh + padPts) : fy + fh + padPts;
            fx = left;
            fy = top;
            fw = Math.Max(1.0, right - left);
            fh = Math.Max(1.0, bottom - top);
        }

        var masks = new List<NormalizedMaskBoxDto>();
        if (TryGetProp(fig, "labelMasks", out var masksEl) && masksEl.ValueKind == JsonValueKind.Array && fw > 0 && fh > 0)
        {
            foreach (var m in masksEl.EnumerateArray())
            {
                if (!TryGetProp(m, "boundingBoxPts", out var mbox))
                    continue;
                double nx = Clamp01((GetDouble(mbox, "x") - fx) / fw);
                double ny = Clamp01((GetDouble(mbox, "y") - fy) / fh);
                double nw = Clamp01(Math.Min(1.0 - nx, GetDouble(mbox, "width") / fw));
                double nh = Clamp01(Math.Min(1.0 - ny, GetDouble(mbox, "height") / fh));
                masks.Add(new NormalizedMaskBoxDto(
                    Index: GetInt(m, "index"),
                    X: nx,
                    Y: ny,
                    Width: nw,
                    Height: nh,
                    LabelText: GetString(m, "labelText"),
                    Style: GetString(m, "style") ?? "solid"));
            }
        }

        return masks;
    }

    public static MelomgDefaultsDto ParseDefaults(JsonElement data) =>
        new(
            Format: GetString(data, "format") ?? "png",
            Dpi: GetInt(data, "dpi") is > 0 and var dpi ? dpi : 150,
            Quality: GetString(data, "quality") ?? "90",
            PaddingPx: GetInt(data, "paddingPx"),
            IncludeCaption: GetBool(data, "includeCaption"),
            IncludeMetadata: GetBool(data, "includeMetadata"),
            EmitManifest: GetBool(data, "emitManifest"),
            TightBounds: GetBool(data, "tightBounds"),
            ExtractContour: GetBool(data, "extractContour"),
            MaskStyle: GetString(data, "maskStyle") ?? "solid",
            MaskColorHex: GetString(data, "maskColorHex") ?? "#1E293B",
            MaskMode: GetString(data, "maskMode") ?? "apply",
            PreferPolygonMasks: GetBool(data, "preferPolygonMasks"),
            DefaultProvider: GetString(data, "defaultProvider") ?? "directml",
            AutoInstallRuntime: GetBool(data, "autoInstallRuntime"),
            OfflineByDefault: GetBool(data, "offlineByDefault"),
            TextFormat: GetString(data, "textFormat") ?? "markdown",
            ExcludeHeadersFooters: GetBool(data, "excludeHeadersFooters"),
            DeHyphenate: GetBool(data, "deHyphenate"),
            NormalizeLigatures: GetBool(data, "normalizeLigatures"),
            TightLabelMasks: GetBool(data, "tightLabelMasks"),
            MaskPaddingPx: TryGetProp(data, "maskPaddingPx", out var mpEl) && mpEl.ValueKind == JsonValueKind.Number && mpEl.TryGetInt32(out int mp) ? mp : 1,
            EmitCoords: GetBool(data, "emitCoords"),
            TableFormat: GetString(data, "tableFormat") ?? "image",
            SplitPanels: GetBool(data, "splitPanels"),
            PreserveVectors: GetBool(data, "preserveVectors"));

    public static PdfCacheStatusDto ParseCacheStatus(JsonElement data) =>
        new(
            CachedDocumentCount: GetInt(data, "cachedDocumentCount"),
            OrphanTempCount: GetInt(data, "orphanTempCount"),
            StaleRegistryCount: GetInt(data, "staleRegistryCount"),
            TotalBytes: GetLong(data, "totalBytes"),
            CacheDirectory: GetString(data, "cacheDirectory") ?? string.Empty);

    public static PdfCacheClearResultDto ParseCacheClearResult(JsonElement data) =>
        new(
            RemovedDocuments: GetInt(data, "removedDocuments"),
            RemovedTempDirs: GetInt(data, "removedTempDirs"),
            PrunedRegistryEntries: GetInt(data, "prunedRegistryEntries"),
            FreedBytes: GetLong(data, "freedBytes"),
            CacheDirectory: GetString(data, "cacheDirectory") ?? string.Empty);

    public static PdfExtractedTextDto ParseExtractedText(JsonElement data, string fallbackTarget, string fallbackFormat)
    {
        List<PdfTextBlockDto>? blocks = null;
        if (TryGetProp(data, "blocks", out var blocksEl) && blocksEl.ValueKind == JsonValueKind.Array)
        {
            blocks = [];
            foreach (var b in blocksEl.EnumerateArray())
            {
                int? blockHeadingLevel = TryGetProp(b, "headingLevel", out var hlEl) && hlEl.ValueKind == JsonValueKind.Number && hlEl.TryGetInt32(out int hl) ? hl : null;
                blocks.Add(new PdfTextBlockDto(
                    Index: GetInt(b, "index"),
                    PageNumber: GetInt(b, "pageNumber"),
                    Kind: GetString(b, "kind") ?? "paragraph",
                    HeadingLevel: blockHeadingLevel,
                    Text: GetString(b, "text") ?? string.Empty,
                    FontSize: GetDouble(b, "fontSize"),
                    IsBold: GetBool(b, "isBold"),
                    IsItalic: GetBool(b, "isItalic")));
            }
        }

        return new PdfExtractedTextDto(
            DocumentId: GetString(data, "documentId"),
            SourcePdfPath: GetString(data, "sourcePdfPath") ?? fallbackTarget,
            PageCount: GetInt(data, "pageCount"),
            Format: GetString(data, "format") ?? fallbackFormat,
            BlockCount: GetInt(data, "blockCount"),
            HeadingCount: GetInt(data, "headingCount"),
            ParagraphCount: GetInt(data, "paragraphCount"),
            FromCache: GetBool(data, "fromCache"),
            Markdown: GetString(data, "markdown"),
            Blocks: blocks);
    }

    public static PdfBundleResultDto ParseBundleResult(JsonElement data, PdfBundleRequest request)
    {
        var sections = new List<PdfBundleSectionDto>();
        if (TryGetProp(data, "sections", out var secsEl) && secsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var sec in secsEl.EnumerateArray())
            {
                var parents = new List<string>();
                if (TryGetProp(sec, "parentHeadings", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in pEl.EnumerateArray())
                        if (p.ValueKind == JsonValueKind.String && p.GetString() is { } ps)
                            parents.Add(ps);
                }

                var assets = new List<PdfBundleAssetDto>();
                if (TryGetProp(sec, "assets", out var aEl) && aEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aEl.EnumerateArray())
                    {
                        assets.Add(new PdfBundleAssetDto(
                            FigureId: GetString(a, "figureId") ?? string.Empty,
                            Category: GetString(a, "category") ?? "figure",
                            FigureNumber: GetString(a, "figureNumber"),
                            PageNumber: GetInt(a, "pageNumber"),
                            Caption: GetString(a, "caption"),
                            ImagePath: GetString(a, "imagePath"),
                            MarkdownPath: GetString(a, "markdownPath"),
                            CoordsPath: GetString(a, "coordsPath"),
                            VectorSvgPath: GetString(a, "vectorSvgPath"),
                            ParentFigureId: GetString(a, "parentFigureId"),
                            PanelLabel: GetString(a, "panelLabel")));
                    }
                }

                sections.Add(new PdfBundleSectionDto(
                    Index: GetInt(sec, "index"),
                    Level: GetInt(sec, "level"),
                    Title: GetString(sec, "title") ?? string.Empty,
                    Slug: GetString(sec, "slug") ?? string.Empty,
                    IsFolder: GetBool(sec, "isFolder"),
                    ParentHeadings: parents,
                    StartPage: GetInt(sec, "startPage"),
                    EndPage: GetInt(sec, "endPage"),
                    ContentPath: GetString(sec, "contentPath") ?? string.Empty,
                    FolderPath: GetString(sec, "folderPath"),
                    BlockCount: GetInt(sec, "blockCount"),
                    Assets: assets));
            }
        }

        return new PdfBundleResultDto(
            DocumentId: GetString(data, "documentId") ?? string.Empty,
            SourcePdfPath: GetString(data, "sourcePdfPath") ?? request.Target,
            OutputDirectory: GetString(data, "outputDirectory") ?? request.OutputDirectory ?? string.Empty,
            SplitMode: GetString(data, "splitMode") ?? request.SplitMode,
            SplitLevel: GetInt(data, "splitLevel"),
            FolderThreshold: GetInt(data, "folderThreshold"),
            AssetLayout: GetString(data, "assetLayout") ?? request.AssetLayout,
            TableFormat: GetString(data, "tableFormat") ?? request.TableFormat,
            PageCount: GetInt(data, "pageCount"),
            SectionCount: GetInt(data, "sectionCount"),
            AssetCount: GetInt(data, "assetCount"),
            ManifestPath: GetString(data, "manifestPath") ?? string.Empty,
            BulkAssetsDirectory: GetString(data, "bulkAssetsDirectory"),
            Sections: sections);
    }

    private static List<PdfDocumentFigureOutlineDto> ParseFigureOutlines(JsonElement data)
    {
        var figures = new List<PdfDocumentFigureOutlineDto>();
        if (TryGetProp(data, "figures", out var figsEl) && figsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in figsEl.EnumerateArray())
            {
                figures.Add(new PdfDocumentFigureOutlineDto(
                    Index: GetInt(f, "i"),
                    FigureId: GetString(f, "id") ?? string.Empty,
                    FigureNumber: GetString(f, "num"),
                    PageNumber: GetInt(f, "page"),
                    Category: GetString(f, "category") ?? "figure",
                    Label: GetString(f, "label") ?? string.Empty,
                    Caption: GetString(f, "caption")));
            }
        }
        return figures;
    }

    private static PdfVocabDto? ParseVocab(JsonElement data)
    {
        if (!TryGetProp(data, "vocab", out var vocabEl) || vocabEl.ValueKind != JsonValueKind.Object)
            return null;

        var prefixes = new List<string>();
        if (TryGetProp(vocabEl, "prefixes", out var prefsEl) && prefsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in prefsEl.EnumerateArray())
                if (p.ValueKind == JsonValueKind.String && p.GetString() is { } ps)
                    prefixes.Add(ps);
        }

        return new PdfVocabDto(
            Primary: GetString(vocabEl, "primary"),
            Prefixes: prefixes,
            Style: GetString(vocabEl, "style") ?? "none",
            Numbered: GetInt(vocabEl, "numbered"),
            Unnumbered: GetInt(vocabEl, "unnumbered"));
    }

    private static string? ExtractTrailingStderrEnvelope(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        var lines = stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : null;
    }

    private static bool TryGetProp(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
            return obj.TryGetProperty(name, out value);
        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool GetBool(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : 0;

    private static long GetLong(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : 0;

    private static double GetDouble(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) ? v : 0.0;

    private static double Clamp01(double value) => Math.Clamp(value, 0.0, 1.0);
}
