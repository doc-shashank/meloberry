using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Lightweight subprocess adapter bridging Meloberry hosts (CLI/GUI) to standalone <c>melomg.exe --json</c>
/// while delegating executable discovery to <see cref="MelomgExecutableLocator"/> and JSON parsing to
/// <see cref="MelomgJsonParser"/>.
/// </summary>
public sealed class ProcessMelomgAdapter(
    MeloberryStorageOptions storageOptions,
    IWorkingDirectoryProvider workingDirectoryProvider) : IPdfFigureExtractionPort
{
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

    public static string? ResolveExecutablePath(
        string? configuredPath,
        string? baseDirectory = null,
        string? envExecutable = null,
        string? pathVariable = null,
        IReadOnlyList<string>? registryInstallDirectories = null) =>
        MelomgExecutableLocator.ResolveExecutablePath(
            configuredPath, baseDirectory, envExecutable, pathVariable, registryInstallDirectories);

    public static Result<JsonElement> ParseMelomgEnvelope(string stdout, string stderr, int exitCode) =>
        MelomgJsonParser.ParseMelomgEnvelope(stdout, stderr, exitCode);

    public static IReadOnlyList<NormalizedMaskBoxDto> ParseFigureMasksWithDpi(
        JsonElement figureRoot,
        int paddingPx,
        int effectiveDpi) =>
        MelomgJsonParser.ParseFigureMasksWithDpi(figureRoot, paddingPx, effectiveDpi);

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
            var parsed = MelomgJsonParser.ParseRuntimeStatus(exec.Value);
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
        return MelomgJsonParser.ParseRuntimeStatus(exec.Value);
    }

    public async Task<Result<PdfDocumentSummaryDto>> GetDocumentSummaryAsync(
        string documentId,
        string? sourcePdfPath = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(documentId))
            return new Error("Pdf.InvalidDocumentId", "Document ID is required.", ErrorType.Validation);

        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["get", documentId.Trim(), "--view", "outline"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseDocumentSummary(
            exec.Value,
            fallbackPdfPath: sourcePdfPath ?? documentId.Trim(),
            fallbackWorkspaceDirectory: workingDirectoryProvider.GetCurrentDirectory());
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

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => MelomgJsonParser.TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseDocumentSummary(exec.Value, pdfPath, workspaceDirectory);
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
                if (!string.IsNullOrWhiteSpace(sel)) args.Add(sel.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.OutputDirectory)) { args.Add("-o"); args.Add(request.OutputDirectory); }
        if (!string.IsNullOrWhiteSpace(request.Format)) { args.Add("--format"); args.Add(request.Format); }
        if (request.Dpi.HasValue) { args.Add("--dpi"); args.Add(request.Dpi.Value.ToString(CultureInfo.InvariantCulture)); }
        if (request.PaddingPx.HasValue) { args.Add("--padding"); args.Add(request.PaddingPx.Value.ToString(CultureInfo.InvariantCulture)); }
        if (request.IncludeCaption) args.Add("--include-caption");
        if (request.DetectLabelsMetadataOnly) args.Add("--detect-labels");
        if (request.EmitCoords) args.Add("--coords");
        if (request.TightLabelMasks) args.Add("--tight-label-masks");
        if (request.MaskPaddingPx.HasValue) { args.Add("--mask-padding"); args.Add(request.MaskPaddingPx.Value.ToString(CultureInfo.InvariantCulture)); }
        if (!string.IsNullOrWhiteSpace(request.TableFormat)) { args.Add("--table-format"); args.Add(request.TableFormat.Trim()); }
        if (request.SplitPanels) args.Add("--split-panels");
        if (request.PreserveVectors) args.Add("--preserve-vectors");
        if (request.ObfuscateAllLabels) args.Add("--mask-all");
        if (!string.IsNullOrWhiteSpace(request.ObfuscateLabelPatterns)) { args.Add("--mask-match"); args.Add(request.ObfuscateLabelPatterns); }
        if (request.IgnoreSavedMasks) args.Add("--no-masks");
        if (!string.IsNullOrWhiteSpace(request.ObfuscateStyle)) { args.Add("--mask-style"); args.Add(request.ObfuscateStyle); }
        if (!string.IsNullOrWhiteSpace(request.ObfuscateColorHex)) { args.Add("--mask-color"); args.Add(request.ObfuscateColorHex); }
        if (request.IncludeMetadata) args.Add("--meta");
        if (request.RetainDatabase) args.Add("--retain-db");
        if (request.Offline) args.Add("--offline");
        if (request.ConfidenceThreshold.HasValue) { args.Add("--confidence"); args.Add(request.ConfidenceThreshold.Value.ToString("0.###", CultureInfo.InvariantCulture)); }
        if (onProgress is not null) args.Add("--progress");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => MelomgJsonParser.TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(MelomgJsonParser.ParseExtractedFigures(exec.Value));
    }

    public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx = 6,
        CancellationToken ct = default) =>
        AutoMaskFigureAsync(figureId, paddingPx, dpi: null, ct);

    public async Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx,
        int? dpi,
        CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var autoExec = await RunJsonCommandAsync(exe, ["mask", figureId, "auto"], onStderrLine: null, ct);
        if (!autoExec.IsSuccess) return autoExec.Error!;

        var getExec = await RunJsonCommandAsync(exe, ["get", figureId, "--view", "full"], onStderrLine: null, ct);
        if (!getExec.IsSuccess) return getExec.Error!;

        int effectiveDpi = dpi is >= 36 and <= 1200 ? dpi.Value : 150;
        if (!dpi.HasValue)
        {
            var cfgRes = await GetDefaultsAsync(ct);
            if (cfgRes.IsSuccess && cfgRes.Value.Dpi is >= 36 and <= 1200)
                effectiveDpi = cfgRes.Value.Dpi;
        }

        return Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success(
            MelomgJsonParser.ParseFigureMasksWithDpi(getExec.Value, paddingPx, effectiveDpi));
    }

    public async Task<Result<MelomgDefaultsDto>> GetDefaultsAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["config", "get"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseDefaults(exec.Value);
    }

    public async Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["cache", "status"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseCacheStatus(exec.Value);
    }

    public async Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath();
        if (exe is null) return MissingExecutableError();

        var exec = await RunJsonCommandAsync(exe, ["cache", "clear"], onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseCacheClearResult(exec.Value);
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
        if (!string.IsNullOrWhiteSpace(pages)) { args.Add("--pages"); args.Add(pages.Trim()); }
        if (!string.IsNullOrWhiteSpace(headingQuery)) { args.Add("--heading"); args.Add(headingQuery.Trim()); }
        if (headingLevel.HasValue) { args.Add("--level"); args.Add(headingLevel.Value.ToString(CultureInfo.InvariantCulture)); }
        if (!includeTables) args.Add("--no-tables");
        if (includeCaptions) args.Add("--include-captions");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: null, ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseExtractedText(exec.Value, target, format);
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
        if (!string.IsNullOrWhiteSpace(request.OutputDirectory)) { args.Add("-o"); args.Add(request.OutputDirectory); }
        if (!string.IsNullOrWhiteSpace(request.SplitMode)) { args.Add("--split"); args.Add(request.SplitMode.Trim()); }
        args.Add("--split-level"); args.Add(request.SplitLevel.ToString(CultureInfo.InvariantCulture));
        args.Add("--folder-threshold"); args.Add(request.FolderThreshold.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(request.HeadingQuery)) { args.Add("--heading"); args.Add(request.HeadingQuery.Trim()); }
        if (!string.IsNullOrWhiteSpace(request.Pages)) { args.Add("--pages"); args.Add(request.Pages.Trim()); }
        if (!request.IncludeImages) args.Add("--no-images");
        if (!string.IsNullOrWhiteSpace(request.AssetLayout)) { args.Add("--asset-layout"); args.Add(request.AssetLayout.Trim()); }
        if (!string.IsNullOrWhiteSpace(request.TableFormat)) { args.Add("--table-format"); args.Add(request.TableFormat.Trim()); }
        if (!string.IsNullOrWhiteSpace(request.Format)) { args.Add("--format"); args.Add(request.Format.Trim()); }
        if (request.Dpi.HasValue) { args.Add("--dpi"); args.Add(request.Dpi.Value.ToString(CultureInfo.InvariantCulture)); }
        if (!string.IsNullOrWhiteSpace(request.Quality)) { args.Add("--quality"); args.Add(request.Quality.Trim()); }
        if (request.EmitCoords) args.Add("--coords");
        if (request.TightLabelMasks) args.Add("--tight-label-masks");
        if (request.MaskPaddingPx.HasValue) { args.Add("--mask-padding"); args.Add(request.MaskPaddingPx.Value.ToString(CultureInfo.InvariantCulture)); }
        if (request.SplitPanels) args.Add("--split-panels");
        if (request.PreserveVectors) args.Add("--preserve-vectors");
        if (request.RetainDatabase) args.Add("--retain-db");
        if (request.Offline) args.Add("--offline");
        if (onProgress is not null) args.Add("--progress");

        var exec = await RunJsonCommandAsync(exe, args, onStderrLine: line => MelomgJsonParser.TryForwardProgressLine(line, onProgress), ct);
        if (!exec.IsSuccess) return exec.Error!;

        return MelomgJsonParser.ParseBundleResult(exec.Value, request);
    }

    private string? ResolveExecutablePath() =>
        MelomgExecutableLocator.ResolveExecutablePath(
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

        psi.ArgumentList.Add("--app-data");
        psi.ArgumentList.Add(storageOptions.MelomgAppDataDirectory);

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

        return MelomgJsonParser.ParseMelomgEnvelope(stdout, stderr, process.ExitCode);
    }

    private static Error MissingExecutableError() =>
        new(
            "PdfExtraction.Unavailable",
            "melomg.exe was not found beside Meloberry.exe, in sibling MELOMG folder, or on PATH. Install the MELOMG package or set MELOMG_EXE.",
            ErrorType.NotFound);
}
