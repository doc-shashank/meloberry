using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Lightweight subprocess adapter bridging Meloberry hosts (CLI/GUI) to standalone melomg.exe (--json)
/// so Meloberry remains free of WinRT projections (Microsoft.Windows.SDK.NET) and ONNX Runtime assemblies.
/// </summary>
public sealed class ProcessMelomgAdapter(
    MeloberryStorageOptions storageOptions,
    IWorkingDirectoryProvider workingDirectoryProvider) : IPdfFigureExtractionPort
{
    private const string MelomgExeName = "melomg.exe";
    private static readonly string[] MelomgPathNames = [MelomgExeName];
    private static readonly object RuntimeCacheLock = new();
    private static readonly TimeSpan RuntimeCacheTtl = TimeSpan.FromSeconds(5);
    private static string? _cachedRuntimeKey;
    private static DateTime _cachedRuntimeExpiresUtc;
    private static PdfRuntimeStatusDto? _cachedRuntimeStatus;
    private static string? _inflightRuntimeKey;
    private static Task<Result<PdfRuntimeStatusDto>>? _inflightRuntimeTask;

    public static void InvalidateRuntimeStatusCache()
    {
        lock (RuntimeCacheLock)
        {
            _cachedRuntimeKey = null;
            _cachedRuntimeStatus = null;
            _cachedRuntimeExpiresUtc = DateTime.MinValue;
            _inflightRuntimeKey = null;
            _inflightRuntimeTask = null;
        }
    }

    public bool IsAvailable => ResolveExecutablePath() is not null;

    public async Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null)
        {
            var melomgAppDataDir = storageOptions.MelomgAppDataDirectory;
            var runtimeDir = Path.Combine(melomgAppDataDir, "runtime");
            var pretrainedPath = Path.Combine(melomgAppDataDir, "models", "doclayout_yolo_docstructbench_imgsz1024.onnx");
            return new PdfRuntimeStatusDto(
                IsInstalled: false,
                InstalledProvider: "none",
                ActiveInferenceEngine: "melomg-cli-missing",
                InstalledVersion: null,
                RuntimeDirectory: runtimeDir,
                ActiveModelName: null,
                ActiveModelPath: null,
                PretrainedModelInstalled: File.Exists(pretrainedPath),
                PretrainedModelPath: pretrainedPath,
                TotalInstalledBytes: 0,
                DiagnosticMessage: "Standalone melomg.exe not found beside Meloberry.exe, in MELOMG folder, via Windows registry, or on PATH. Install Meloberry MELOMG or set MELOMG_EXE.");
        }

        var cacheKey = $"{exe}|{storageOptions.MelomgAppDataDirectory}";
        Task<Result<PdfRuntimeStatusDto>>? sharedTask;
        lock (RuntimeCacheLock)
        {
            if (_cachedRuntimeStatus is not null &&
                string.Equals(_cachedRuntimeKey, cacheKey, StringComparison.OrdinalIgnoreCase) &&
                DateTime.UtcNow < _cachedRuntimeExpiresUtc)
            {
                return _cachedRuntimeStatus;
            }

            if (_inflightRuntimeTask is not null &&
                string.Equals(_inflightRuntimeKey, cacheKey, StringComparison.OrdinalIgnoreCase))
            {
                sharedTask = _inflightRuntimeTask;
            }
            else
            {
                sharedTask = FetchAndCacheRuntimeStatusAsync(exe, cacheKey);
                _inflightRuntimeKey = cacheKey;
                _inflightRuntimeTask = sharedTask;
            }
        }

        return await sharedTask.WaitAsync(ct);
    }

    private async Task<Result<PdfRuntimeStatusDto>> FetchAndCacheRuntimeStatusAsync(string exe, string cacheKey)
    {
        try
        {
            var exec = await RunJsonCommandAsync(exe, ["runtime", "status"], onStderrLine: null, CancellationToken.None);
            if (!exec.IsSuccess) return exec.Error!;
            var parsed = ParseRuntimeStatus(exec.Value);
            lock (RuntimeCacheLock)
            {
                _cachedRuntimeKey = cacheKey;
                _cachedRuntimeStatus = parsed;
                _cachedRuntimeExpiresUtc = DateTime.UtcNow.Add(RuntimeCacheTtl);
            }
            return parsed;
        }
        finally
        {
            lock (RuntimeCacheLock)
            {
                if (string.Equals(_inflightRuntimeKey, cacheKey, StringComparison.OrdinalIgnoreCase))
                {
                    _inflightRuntimeKey = null;
                    _inflightRuntimeTask = null;
                }
            }
        }
    }

    public async Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(
        string provider,
        bool includeModel,
        Action<string>? onProgress,
        CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var normalizedProvider = string.IsNullOrWhiteSpace(provider) ? "directml" : provider.Trim();
        var args = new List<string> { "runtime", "install", "--provider", normalizedProvider };
        if (!includeModel) args.Add("--skip-model");

        onProgress?.Invoke($"Invoking {Path.GetFileName(exe)} runtime install --provider {normalizedProvider}...");
        Action<string>? filteredProgress = onProgress is null
            ? null
            : line =>
            {
                if (!line.TrimStart().StartsWith('{'))
                    onProgress(line);
            };
        var exec = await RunJsonCommandAsync(exe, args, filteredProgress, ct);
        if (!exec.IsSuccess) return exec.Error!;
        InvalidateRuntimeStatusCache();
        onProgress?.Invoke("MELOMG runtime setup completed.");
        return ParseRuntimeStatus(exec.Value);
    }

    public async Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride = null,
        bool refresh = false,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var args = new List<string>(BuildIngestArguments(pdfPath, confidenceOverride, refresh));
        if (onProgress is not null) args.Add("--progress");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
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

        PdfVocabDto? vocab = null;
        if (TryGetProp(data, "vocab", out var vocabEl) && vocabEl.ValueKind == JsonValueKind.Object)
        {
            var prefixes = new List<string>();
            if (TryGetProp(vocabEl, "prefixes", out var prefsEl) && prefsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in prefsEl.EnumerateArray())
                    if (p.ValueKind == JsonValueKind.String && p.GetString() is { } ps)
                        prefixes.Add(ps);
            }
            vocab = new PdfVocabDto(
                Primary: GetString(vocabEl, "primary"),
                Prefixes: prefixes,
                Style: GetString(vocabEl, "style") ?? "none",
                Numbered: GetInt(vocabEl, "numbered"),
                Unnumbered: GetInt(vocabEl, "unnumbered"));
        }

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

        return new PdfDocumentSummaryDto(
            DocumentId: GetString(data, "id") ?? string.Empty,
            Title: GetString(data, "title") ?? Path.GetFileNameWithoutExtension(pdfPath),
            WorkspaceDirectory: GetString(data, "workspaceDirectory") ?? workspaceDirectory,
            StoredPdfPath: GetString(data, "storedPdfPath") ?? pdfPath,
            PageCount: GetInt(data, "pages"),
            FigureCount: GetInt(data, "figureCount"),
            ModelName: GetString(data, "modelName") ?? "builtin",
            ConfidenceThreshold: GetDouble(data, "confidenceThreshold"),
            InferenceEngine: GetString(data, "inferenceEngine") ?? "managed-fallback",
            Figures: figures,
            Vocab: vocab,
            Anomalies: anomalies,
            SuspectPages: suspectPages);
    }

    public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
        PdfExtractRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var args = new List<string> { "extract", request.Target };
        if (request.Selectors is { Count: > 0 })
        {
            foreach (var sel in request.Selectors)
            {
                if (!string.IsNullOrWhiteSpace(sel))
                    args.Add(sel.Trim());
            }
        }

        if (!string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            args.Add("-o");
            args.Add(request.OutputDirectory);
        }
        if (!string.IsNullOrWhiteSpace(request.Format))
        {
            args.Add("--format");
            args.Add(request.Format);
        }
        if (request.Dpi.HasValue)
        {
            args.Add("--dpi");
            args.Add(request.Dpi.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (request.PaddingPx.HasValue)
        {
            args.Add("--padding");
            args.Add(request.PaddingPx.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (request.IncludeCaption) args.Add("--include-caption");
        if (request.DetectLabelsMetadataOnly) args.Add("--detect-labels");
        if (request.EmitCoords) args.Add("--coords");
        if (request.TightLabelMasks) args.Add("--tight-label-masks");
        if (request.MaskPaddingPx.HasValue)
        {
            args.Add("--mask-padding");
            args.Add(request.MaskPaddingPx.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(request.TableFormat))
        {
            args.Add("--table-format");
            args.Add(request.TableFormat.Trim());
        }
        if (request.SplitPanels) args.Add("--split-panels");
        if (request.PreserveVectors) args.Add("--preserve-vectors");
        if (request.ObfuscateAllLabels) args.Add("--mask-all");
        if (!string.IsNullOrWhiteSpace(request.ObfuscateLabelPatterns))
        {
            args.Add("--mask-match");
            args.Add(request.ObfuscateLabelPatterns);
        }
        if (request.IgnoreSavedMasks) args.Add("--no-masks");
        if (!string.IsNullOrWhiteSpace(request.ObfuscateStyle))
        {
            args.Add("--mask-style");
            args.Add(request.ObfuscateStyle);
        }
        if (!string.IsNullOrWhiteSpace(request.ObfuscateColorHex))
        {
            args.Add("--mask-color");
            args.Add(request.ObfuscateColorHex);
        }
        if (request.IncludeMetadata) args.Add("--meta");
        if (request.RetainDatabase) args.Add("--retain-db");
        if (request.Offline) args.Add("--offline");
        if (request.ConfidenceThreshold.HasValue)
        {
            args.Add("--confidence");
            args.Add(request.ConfidenceThreshold.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (onProgress is not null) args.Add("--progress");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        var extracted = new List<PdfExtractedFigureDto>();
        if (TryGetProp(exec.Value, "artifacts", out var artifactsEl) && artifactsEl.ValueKind == JsonValueKind.Array)
        {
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
        }

        return extracted;
    }

    private static void TryForwardProgressLine(string? line, Action<PdfProgressDto>? onProgress)
    {
        if (onProgress is null || string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{')) return;
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (!TryGetProp(root, "type", out var typeEl) || !string.Equals(typeEl.GetString(), "progress", StringComparison.OrdinalIgnoreCase))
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

    public async Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx = 6,
        CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var autoExec = await RunJsonCommandAsync(exe, ["mask", figureId, "auto"], onStderrLine: null, ct);
        if (!autoExec.IsSuccess) return autoExec.Error!;

        var getExec = await RunJsonCommandAsync(exe, ["get", figureId, "--view", "full"], onStderrLine: null, ct);
        if (!getExec.IsSuccess) return getExec.Error!;

        var fig = getExec.Value;
        double fx = 0, fy = 0, fw = 0, fh = 0;
        if (TryGetProp(fig, "boundingBoxPts", out var fbox) &&
            fbox.ValueKind == JsonValueKind.Object)
        {
            fx = GetDouble(fbox, "x");
            fy = GetDouble(fbox, "y");
            fw = GetDouble(fbox, "width");
            fh = GetDouble(fbox, "height");
        }

        double pageW = GetDouble(fig, "pageWidthPts");
        double pageH = GetDouble(fig, "pageHeightPts");
        if (paddingPx > 0 && fw > 0 && fh > 0)
        {
            double padPts = paddingPx * (72.0 / 150.0);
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

    public static IReadOnlyList<string> BuildIngestArguments(string pdfPath, double? confidenceOverride = null, bool refresh = false)
    {
        var args = new List<string> { "ingest", pdfPath, "--retain-db" };
        if (refresh)
            args.Add("--refresh");
        if (confidenceOverride.HasValue)
        {
            args.Add("--confidence");
            args.Add(confidenceOverride.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }
        return args;
    }

    public async Task<Result<MelomgDefaultsDto>> GetDefaultsAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["config", "get"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
        return new MelomgDefaultsDto(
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
    }

    public async Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["cache", "status"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
        return new PdfCacheStatusDto(
            CachedDocumentCount: GetInt(data, "cachedDocumentCount"),
            OrphanTempCount: GetInt(data, "orphanTempCount"),
            StaleRegistryCount: GetInt(data, "staleRegistryCount"),
            TotalBytes: GetLong(data, "totalBytes"),
            CacheDirectory: GetString(data, "cacheDirectory") ?? string.Empty);
    }

    public async Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["cache", "clear"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
        return new PdfCacheClearResultDto(
            RemovedDocuments: GetInt(data, "removedDocuments"),
            RemovedTempDirs: GetInt(data, "removedTempDirs"),
            PrunedRegistryEntries: GetInt(data, "prunedRegistryEntries"),
            FreedBytes: GetLong(data, "freedBytes"),
            CacheDirectory: GetString(data, "cacheDirectory") ?? string.Empty);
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
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var args = new List<string> { "text", target, "--format", string.IsNullOrWhiteSpace(format) ? "markdown" : format.Trim() };
        if (!string.IsNullOrWhiteSpace(pages))
        {
            args.Add("--pages");
            args.Add(pages.Trim());
        }
        if (!string.IsNullOrWhiteSpace(headingQuery))
        {
            args.Add("--heading");
            args.Add(headingQuery.Trim());
        }
        if (headingLevel.HasValue)
        {
            args.Add("--level");
            args.Add(headingLevel.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (!includeTables) args.Add("--no-tables");
        if (includeCaptions) args.Add("--include-captions");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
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
            SourcePdfPath: GetString(data, "sourcePdfPath") ?? target,
            PageCount: GetInt(data, "pageCount"),
            Format: GetString(data, "format") ?? format,
            BlockCount: GetInt(data, "blockCount"),
            HeadingCount: GetInt(data, "headingCount"),
            ParagraphCount: GetInt(data, "paragraphCount"),
            FromCache: GetBool(data, "fromCache"),
            Markdown: GetString(data, "markdown"),
            Blocks: blocks);
    }

    public async Task<Result<PdfBundleResultDto>> BundleDocumentAsync(
        PdfBundleRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var args = new List<string> { "bundle", request.Target };
        if (!string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            args.Add("-o");
            args.Add(request.OutputDirectory);
        }
        if (!string.IsNullOrWhiteSpace(request.SplitMode))
        {
            args.Add("--split");
            args.Add(request.SplitMode.Trim());
        }
        args.Add("--split-level");
        args.Add(request.SplitLevel.ToString(CultureInfo.InvariantCulture));
        args.Add("--folder-threshold");
        args.Add(request.FolderThreshold.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(request.HeadingQuery))
        {
            args.Add("--heading");
            args.Add(request.HeadingQuery.Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.Pages))
        {
            args.Add("--pages");
            args.Add(request.Pages.Trim());
        }
        if (!request.IncludeImages) args.Add("--no-images");
        if (!string.IsNullOrWhiteSpace(request.AssetLayout))
        {
            args.Add("--asset-layout");
            args.Add(request.AssetLayout.Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.TableFormat))
        {
            args.Add("--table-format");
            args.Add(request.TableFormat.Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.Format))
        {
            args.Add("--format");
            args.Add(request.Format.Trim());
        }
        if (request.Dpi.HasValue)
        {
            args.Add("--dpi");
            args.Add(request.Dpi.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(request.Quality))
        {
            args.Add("--quality");
            args.Add(request.Quality.Trim());
        }
        if (request.EmitCoords) args.Add("--coords");
        if (request.TightLabelMasks) args.Add("--tight-label-masks");
        if (request.MaskPaddingPx.HasValue)
        {
            args.Add("--mask-padding");
            args.Add(request.MaskPaddingPx.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (request.SplitPanels) args.Add("--split-panels");
        if (request.PreserveVectors) args.Add("--preserve-vectors");
        if (request.RetainDatabase) args.Add("--retain-db");
        if (request.Offline) args.Add("--offline");
        if (onProgress is not null) args.Add("--progress");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        var data = exec.Value;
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

    private const string MelomgRegistryDiscoverySubKey = @"Software\Quartz Technologies\Melomg";
    private static readonly nint HkeyCurrentUser = new(unchecked((int)0x80000001));
    private static readonly nint HkeyLocalMachine = new(unchecked((int)0x80000002));
    private const uint RrfRtRegSz = 0x00000002u;
    private const uint RrfRtRegExpandSz = 0x00000004u;
    private const uint RrfSubkeyWow6464Key = 0x00010000u;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        nint hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        char[]? pvData,
        ref uint pcbData);

    public static string? ResolveExecutablePath(
        string? configuredPath,
        string? baseDirectory = null,
        string? envExecutable = null,
        string? pathVariable = null,
        IReadOnlyList<string>? registryInstallDirectories = null)
    {
        // 1. Explicit configured path, MELOMG_EXE, and local/sibling MELOMG directories (before registry & PATH).
        var found = ExecutableResolver.Resolve(
            configuredPath,
            "MELOMG",
            MelomgExeName,
            MelomgPathNames,
            baseDirectory,
            envExecutable,
            pathVariable: null);

        if (found is not null)
            return found;

        // 2. Windows registry discovery (Software\Quartz Technologies\Melomg -> InstallDir).
        var candidateRegDirs = registryInstallDirectories ?? QueryWindowsRegistryInstallDirectories();
        foreach (var rawDir in candidateRegDirs)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                continue;

            var trimmed = rawDir.Trim().Trim('"');
            if (!Directory.Exists(trimmed))
                continue;

            var regExe = Path.Combine(trimmed, MelomgExeName);
            if (File.Exists(regExe))
                return Path.GetFullPath(regExe);
        }

        // 3. Fall back to PATH lookup.
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            found = ExecutableResolver.Resolve(
                configuredPath: null,
                "MELOMG",
                MelomgExeName,
                MelomgPathNames,
                baseDirectory: baseDirectory,
                envExecutable: null,
                pathVariable: pathVariable);
        }

        return found;
    }

    private static IReadOnlyList<string> QueryWindowsRegistryInstallDirectories()
    {
        var dirs = new List<string>(2);
        AddIfPresent(dirs, TryReadRegistryString(HkeyCurrentUser, MelomgRegistryDiscoverySubKey, "InstallDir"));
        AddIfPresent(dirs, TryReadRegistryString(HkeyLocalMachine, MelomgRegistryDiscoverySubKey, "InstallDir"));
        return dirs;
    }

    private static void AddIfPresent(List<string> dirs, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            dirs.Add(value.Trim());
    }

    private static string? TryReadRegistryString(nint rootKey, string subKey, string valueName)
    {
        try
        {
            const uint flags = RrfRtRegSz | RrfRtRegExpandSz | RrfSubkeyWow6464Key;
            uint sizeBytes = 0;
            int status = RegGetValueW(rootKey, subKey, valueName, flags, out _, null, ref sizeBytes);
            if (status != 0 || sizeBytes < 2 || sizeBytes > 65536)
                return null;

            var buffer = new char[(sizeBytes / 2) + 1];
            status = RegGetValueW(rootKey, subKey, valueName, flags, out _, buffer, ref sizeBytes);
            if (status != 0)
                return null;

            int charCount = (int)(sizeBytes / 2);
            if (charCount > buffer.Length)
                charCount = buffer.Length;
            while (charCount > 0 && buffer[charCount - 1] == '\0')
                charCount--;

            return charCount > 0 ? new string(buffer, 0, charCount) : null;
        }
        catch
        {
            return null;
        }
    }

    private string? ResolveExecutablePath() =>
        ResolveExecutablePath(
            storageOptions.MelomgExecutablePath,
            AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("MELOMG_EXE"),
            Environment.GetEnvironmentVariable("PATH"));

    private async Task<Result<JsonElement>> RunJsonCommandAsync(
        string executablePath,
        IReadOnlyList<string> args,
        Action<string>? onStderrLine,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectoryProvider.GetCurrentDirectory(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("--json");

        var appDataDir = storageOptions.MelomgAppDataDirectory;
        psi.ArgumentList.Add("--app-data");
        psi.ArgumentList.Add(appDataDir);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new Error("Melomg.ProcessStartFailed", $"Failed to launch '{executablePath}'.", ErrorType.Failure);
        }
        catch (Exception ex)
        {
            return new Error("Melomg.ProcessStartFailed", $"Failed to launch '{executablePath}': {ex.Message}", ErrorType.Failure);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrBuilder = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line)
            {
                stderrBuilder.AppendLine(line);
                if (!string.IsNullOrWhiteSpace(line))
                    onStderrLine?.Invoke(line);
            }
        }, ct);

        string stdout;
        string stderr;
        try
        {
            await process.WaitForExitAsync(ct);
            stdout = (await stdoutTask).Trim();
            await stderrTask;
            stderr = stderrBuilder.ToString().Trim();
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }
            _ = stdoutTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _ = stderrTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }
        }

        return ParseMelomgEnvelope(stdout, stderr, process.ExitCode);
    }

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

    private static string? ExtractTrailingStderrEnvelope(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        var lines = stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : null;
    }

    private static PdfRuntimeStatusDto ParseRuntimeStatus(JsonElement el) =>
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

    private static Error MissingExecutableError() =>
        new(
            "PdfExtraction.Unavailable",
            "melomg.exe was not found beside Meloberry.exe, in sibling MELOMG folder, or on PATH. Install the MELOMG package or set MELOMG_EXE.",
            ErrorType.NotFound);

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
