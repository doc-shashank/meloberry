using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;

namespace Meloberry.Infrastructure.Pdf.Models;

/// <summary>
/// Installs, verifies, updates, and removes AppData-hosted ONNX Runtime native DLLs and pretrained weights.
/// </summary>
public sealed class OnnxRuntimeManager : IOnnxRuntimeManager
{
    private const string PendingCleanupFileName = ".pending_cleanup";
    private static readonly ConcurrentDictionary<(string Path, long Length, long MtimeTicks), string> Sha256Cache = new();

    private readonly PdfInfrastructureOptions _options;
    private readonly OnnxProtobufEngine _onnxEngine;
    private readonly NativeOnnxRuntimeSessionHost _sessionHost;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _autoInstallFailedInProcess;
    private volatile string? _lastAutoInstallDiagnostic;

    public OnnxRuntimeManager(PdfInfrastructureOptions options, OnnxProtobufEngine onnxEngine, NativeOnnxRuntimeSessionHost sessionHost)
    {
        _options = options;
        _onnxEngine = onnxEngine;
        _sessionHost = sessionHost;
        TryFlushPendingCleanup();
    }

    public Task<OnnxRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        TryFlushPendingCleanup();
        return Task.FromResult(ReadCurrentStatusInternal());
    }

    public async Task<OnnxRuntimeStatus> EnsureReadyForInferenceAsync(
        bool allowAutoInstall, Action<string>? onProgress = null, bool requirePretrainedModel = true, CancellationToken cancellationToken = default)
    {
        var status = ReadCurrentStatusInternal();
        if ((status.IsInstalled && (!requirePretrainedModel || status.PretrainedModelInstalled)) ||
            !allowAutoInstall || !_options.AutoInstallRuntime || _autoInstallFailedInProcess)
        {
            return status;
        }

        var overallTimeout = TimeSpan.FromTicks(Math.Max(_options.AutoInstallOverallTimeout.Ticks, (_options.AutoInstallConnectTimeout * 6).Ticks));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(overallTimeout);

        try
        {
            string progressMsg = status.IsInstalled
                ? $"DocLayout-YOLO model not found in '{_options.OnnxModelsDirectory}'. Downloading pretrained model..."
                : $"ONNX Runtime not found in '{_options.OnnxRuntimeRootDirectory}'. Downloading ({_options.DefaultRuntimeProvider})...";
            onProgress?.Invoke(progressMsg);
            var res = await InstallAsync(
                new OnnxRuntimeInstallRequest(_options.DefaultRuntimeProvider, IncludeModel: requirePretrainedModel, Force: false), onProgress, cts.Token);
            if (res.IsSuccess) return res.Value;
            _autoInstallFailedInProcess = true;
            _lastAutoInstallDiagnostic = res.Error?.Description;
            return status with { DiagnosticMessage = res.Error?.Description };
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            _autoInstallFailedInProcess = true;
            var diag = $"Auto-install skipped (offline or timed out): {ex.Message}";
            _lastAutoInstallDiagnostic = diag;
            return status with { DiagnosticMessage = diag };
        }
    }

    public async Task<Result<OnnxRuntimeStatus>> InstallAsync(
        OnnxRuntimeInstallRequest request, Action<string>? onProgress = null, CancellationToken cancellationToken = default)
    {
        string provider = (request.Provider ?? _options.DefaultRuntimeProvider).Trim().ToLowerInvariant();
        if (provider is not ("directml" or "cpu"))
            return RuntimeErrors.InvalidProvider(request.Provider ?? string.Empty);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var crossProcessLock = AcquireCrossProcessLock(cancellationToken);
            using var sharedHttp = RuntimePackageDownloader.CreateHttpClient(_options, _options.AutoInstallConnectTimeout);
            TryFlushPendingCleanupCore();

            var existing = ReadCurrentStatusInternal();
            if (existing.IsInstalled && string.Equals(existing.InstalledProvider, provider, StringComparison.OrdinalIgnoreCase) && !request.Force)
            {
                if (request.IncludeModel && !VerifyPretrainedModelOnDisk())
                {
                    var modelOnlyRes = await DownloadAndValidatePretrainedModelAsync(onProgress, sharedHttp, cancellationToken);
                    if (!modelOnlyRes.IsSuccess) return modelOnlyRes.Error!;
                }
                return Result<OnnxRuntimeStatus>.Success(ReadCurrentStatusInternal());
            }

            Directory.CreateDirectory(_options.OnnxRuntimeRootDirectory);
            string version = PdfInfrastructureOptions.PinnedOnnxRuntimeVersion;
            string stagingDir = Path.Combine(_options.OnnxRuntimeRootDirectory, $".staging-{Guid.NewGuid():N}");
            string targetVersionDir = Path.Combine(_options.OnnxRuntimeRootDirectory, version);
            string downloadsDir = Path.Combine(stagingDir, ".downloads");
            Directory.CreateDirectory(downloadsDir);

            string? backupVersionDir = null, backupManifestPath = null;
            bool installSucceeded = false;

            void RollbackTarget()
            {
                _sessionHost.UnloadAllForUninstall();
                if (backupVersionDir is not null && Directory.Exists(backupVersionDir))
                {
                    TryDeleteDirectorySilent(targetVersionDir);
                    try { Directory.Move(backupVersionDir, targetVersionDir); } catch { }
                }
                else
                {
                    TryDeleteDirectorySilent(targetVersionDir);
                }

                if (backupManifestPath is not null && File.Exists(backupManifestPath))
                {
                    TryDeleteFileSilent(_options.OnnxRuntimeManifestPath);
                    try { File.Move(backupManifestPath, _options.OnnxRuntimeManifestPath, overwrite: true); } catch { }
                }
                else
                {
                    TryDeleteFileSilent(_options.OnnxRuntimeManifestPath);
                }
            }

            try
            {
                onProgress?.Invoke($"Downloading Microsoft ONNX Runtime v{version} ({provider}) package...");
                string pkgUrl = provider == "directml" ? _options.DirectMlRuntimePackageUrl : _options.CpuRuntimePackageUrl;
                string? expectedRuntimeSha = provider == "directml" ? _options.ExpectedDirectMlRuntimeSha256 : _options.ExpectedCpuRuntimeSha256;

                string ortNupkgPath = Path.Combine(downloadsDir, "ort.nupkg");
                await RuntimePackageDownloader.DownloadToFileAsync(_options, pkgUrl, ortNupkgPath, _options.AutoInstallConnectTimeout, expectedRuntimeSha, onProgress, "ONNX Runtime", cancellationToken, sharedHttp);
                string rid = PdfInfrastructureOptions.CurrentRuntimeIdentifier;
                const string nativeExt = ".dll";
                const string ortPrimaryName = "onnxruntime.dll";
                string nativePrefix = $"runtimes/{rid}/native/";

                RuntimePackageDownloader.ExtractMatchingFilesFromZip(
                    ortNupkgPath,
                    e => { var n = e.FullName.Replace('\\', '/'); return n.Contains(nativePrefix, StringComparison.OrdinalIgnoreCase) && n.EndsWith(nativeExt, StringComparison.OrdinalIgnoreCase); },
                    stagingDir);

                if (provider == "directml")
                {
                    onProgress?.Invoke($"Downloading Microsoft DirectML v{PdfInfrastructureOptions.PinnedDirectMlVersion} redistributable...");
                    string dmlNupkgPath = Path.Combine(downloadsDir, "dml.nupkg");
                    await RuntimePackageDownloader.DownloadToFileAsync(_options, _options.DirectMlRedistPackageUrl, dmlNupkgPath, _options.AutoInstallConnectTimeout, _options.ExpectedDirectMlRedistSha256, onProgress, "DirectML", cancellationToken, sharedHttp);
                    RuntimePackageDownloader.ExtractMatchingFilesFromZip(
                        dmlNupkgPath,
                        e => { var n = e.FullName.Replace('\\', '/'); return string.Equals(Path.GetFileName(n), "DirectML.dll", StringComparison.OrdinalIgnoreCase) && (n.Contains("x64-win", StringComparison.OrdinalIgnoreCase) || n.Contains("win-x64", StringComparison.OrdinalIgnoreCase)); },
                        stagingDir);
                }

                TryDeleteDirectorySilent(downloadsDir);

                if (!File.Exists(Path.Combine(stagingDir, ortPrimaryName)))
                    return RuntimeErrors.InstallFailed($"Downloaded package archive did not contain {nativePrefix}{ortPrimaryName}.");
                if (provider == "directml" && !File.Exists(Path.Combine(stagingDir, "DirectML.dll")))
                    return RuntimeErrors.InstallFailed("Downloaded DirectML archive did not contain DirectML.dll.");

                var manifestFiles = new List<OnnxRuntimeManifestFile>();
                foreach (var dllPath in Directory.GetFiles(stagingDir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(dllPath);
                    if (!RuntimePackageDownloader.HasNativeBinaryMagic(dllPath))
                        return RuntimeErrors.InstallFailed($"Downloaded binary '{fi.Name}' failed native executable header validation.");
                    manifestFiles.Add(new OnnxRuntimeManifestFile(fi.Name, fi.Length, RuntimePackageDownloader.ComputeSha256Hex(dllPath)));
                }

                _sessionHost.UnloadAllForUninstall();
                if (Directory.Exists(targetVersionDir))
                {
                    string candidateBackupDir = $"{targetVersionDir}.bak-{Guid.NewGuid():N}";
                    Directory.Move(targetVersionDir, candidateBackupDir);
                    backupVersionDir = candidateBackupDir;
                }
                if (File.Exists(_options.OnnxRuntimeManifestPath))
                {
                    string candidateBackupManifest = $"{_options.OnnxRuntimeManifestPath}.bak-{Guid.NewGuid():N}";
                    File.Move(_options.OnnxRuntimeManifestPath, candidateBackupManifest, overwrite: true);
                    backupManifestPath = candidateBackupManifest;
                }

                Directory.Move(stagingDir, targetVersionDir);

                string tmpManifest = Path.Combine(_options.OnnxRuntimeRootDirectory, $".manifest.{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllTextAsync(
                        tmpManifest,
                        JsonSerializer.Serialize(new OnnxRuntimeManifest(version, provider, TimeProvider.System.GetUtcNow(), manifestFiles), RuntimeManifestJsonContext.Default.OnnxRuntimeManifest),
                        cancellationToken);
                    File.Move(tmpManifest, _options.OnnxRuntimeManifestPath, overwrite: true);
                }
                finally
                {
                    TryDeleteFileSilent(tmpManifest);
                }

                if (_options.VerifyNativeLoadOnInstall && !_sessionHost.TryEnsureLoaded(targetVersionDir, provider, out var loadErr))
                {
                    RollbackTarget();
                    return RuntimeErrors.LoadFailed(loadErr ?? "Unknown native load error.");
                }

                if (request.IncludeModel)
                {
                    bool modelValidOnDisk = VerifyPretrainedModelOnDisk();
                    bool needModelDownload = !modelValidOnDisk || (request.Force && string.IsNullOrWhiteSpace(_options.ExpectedPretrainedModelSha256));
                    if (needModelDownload)
                    {
                        var modelRes = await DownloadAndValidatePretrainedModelAsync(onProgress, sharedHttp, cancellationToken);
                        if (!modelRes.IsSuccess) { RollbackTarget(); return modelRes.Error!; }
                    }
                }

                installSucceeded = true;
                _autoInstallFailedInProcess = false;
                _lastAutoInstallDiagnostic = null;
                return Result<OnnxRuntimeStatus>.Success(ReadCurrentStatusInternal());
            }
            catch (OperationCanceledException) { RollbackTarget(); throw; }
            catch (Exception ex) { RollbackTarget(); return RuntimeErrors.InstallFailed(ex.Message); }
            finally
            {
                if (installSucceeded)
                {
                    if (backupVersionDir is not null) TryDeleteDirectorySilent(backupVersionDir);
                    if (backupManifestPath is not null) TryDeleteFileSilent(backupManifestPath);
                }
                TryDeleteDirectorySilent(stagingDir);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<Result<OnnxRuntimeUninstallResult>> UninstallAsync(bool keepModel = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var crossProcessLock = AcquireCrossProcessLock(cancellationToken);
            _sessionHost.UnloadAllForUninstall();
            _autoInstallFailedInProcess = false;
            _lastAutoInstallDiagnostic = null;

            bool removedRuntime = false, removedModel = false;
            int removedCount = 0;
            long freedBytes = 0;
            var pending = new List<string>();

            if (Directory.Exists(_options.OnnxRuntimeRootDirectory))
            {
                foreach (var file in Directory.GetFiles(_options.OnnxRuntimeRootDirectory, "*", SearchOption.AllDirectories))
                {
                    long len = new FileInfo(file).Length;
                    if (TryDeleteFileWithLockTracking(file, pending)) { removedCount++; freedBytes += len; removedRuntime = true; }
                }

                TryDeleteDirectorySilent(_options.OnnxRuntimeRootDirectory);
                var runtimeParent = Path.GetDirectoryName(_options.OnnxRuntimeRootDirectory);
                if (!string.IsNullOrEmpty(runtimeParent)) TryDeleteEmptyParentChain(runtimeParent, _options.AppDataDirectory);
                if (!Directory.Exists(_options.OnnxRuntimeRootDirectory)) removedRuntime = true;
            }

            if (Directory.Exists(_options.OnnxModelsDirectory))
            {
                foreach (var part in Directory.GetFiles(_options.OnnxModelsDirectory, "*.part", SearchOption.TopDirectoryOnly))
                {
                    long len = new FileInfo(part).Length;
                    if (TryDeleteFileWithLockTracking(part, pending)) { removedCount++; freedBytes += len; }
                }

                if (!keepModel)
                {
                    foreach (var managedPath in LayoutModelCatalogService.EnumerateManagedModelPaths(_options))
                    {
                        if (!File.Exists(managedPath)) continue;
                        long len = new FileInfo(managedPath).Length;
                        if (TryDeleteFileWithLockTracking(managedPath, pending))
                        {
                            removedCount++;
                            freedBytes += len;
                            removedModel = true;
                        }
                    }
                }
            }

            if (pending.Count > 0)
            {
                Directory.CreateDirectory(_options.AppDataDirectory);
                await File.WriteAllLinesAsync(PendingCleanupFilePath, pending, cancellationToken);
            }

            return Result<OnnxRuntimeUninstallResult>.Success(new OnnxRuntimeUninstallResult(
                removedRuntime, removedModel, removedCount, freedBytes, _options.OnnxRuntimeRootDirectory, false, pending));
        }
        catch (Exception ex) { return RuntimeErrors.UninstallFailed(ex.Message); }
        finally { _gate.Release(); }
    }

    private string PendingCleanupFilePath => Path.Combine(_options.AppDataDirectory, PendingCleanupFileName);

    private OnnxRuntimeStatus ReadCurrentStatusInternal()
    {
        bool pretrainedExists = VerifyPretrainedModelOnDisk();
        long modelBytes = File.Exists(_options.PretrainedModelPath) ? new FileInfo(_options.PretrainedModelPath).Length : 0;

        OnnxRuntimeManifest? manifest = null;
        if (File.Exists(_options.OnnxRuntimeManifestPath))
        {
            try { manifest = JsonSerializer.Deserialize(File.ReadAllText(_options.OnnxRuntimeManifestPath), RuntimeManifestJsonContext.Default.OnnxRuntimeManifest); }
            catch { manifest = null; }
        }

        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.Version) ||
            string.IsNullOrWhiteSpace(manifest.Provider) ||
            manifest.Files is null)
        {
            if (File.Exists(_options.OnnxRuntimeManifestPath))
            {
                return new OnnxRuntimeStatus(
                    false, "corrupt", "managed-fallback", manifest?.Version, _options.OnnxRuntimeRootDirectory, null, null,
                    pretrainedExists, _options.PretrainedModelPath, modelBytes, [],
                    "Runtime manifest is corrupt or missing required fields; run 'mby pdf runtime install --force'.");
            }

            var baseFiles = pretrainedExists
                ? new List<OnnxRuntimeFileEntry> { new(Path.GetFileName(_options.PretrainedModelPath), _options.PretrainedModelPath, modelBytes, string.Empty) }
                : [];
            return new OnnxRuntimeStatus(
                false, "none", "managed-fallback", null, _options.OnnxRuntimeRootDirectory, null, null,
                pretrainedExists, _options.PretrainedModelPath, modelBytes, baseFiles,
                _lastAutoInstallDiagnostic);
        }

        string versionDir = Path.Combine(_options.OnnxRuntimeRootDirectory, manifest.Version);
        bool validVersionDir = IsPathInsideDirectory(versionDir, _options.OnnxRuntimeRootDirectory);
        var entries = new List<OnnxRuntimeFileEntry>();
        long totalBytes = 0;
        bool allDllsPresent = validVersionDir && manifest.Files.Count > 0;
        bool integrityMismatch = !validVersionDir;

        if (validVersionDir)
        {
            foreach (var mf in manifest.Files)
            {
                if (string.IsNullOrWhiteSpace(mf?.FileName))
                {
                    allDllsPresent = false;
                    integrityMismatch = true;
                    continue;
                }
                string full = Path.Combine(versionDir, mf.FileName);
                if (!IsPathInsideDirectory(full, versionDir))
                {
                    allDllsPresent = false;
                    integrityMismatch = true;
                    continue;
                }
                if (!File.Exists(full)) { allDllsPresent = false; continue; }

                long sz = new FileInfo(full).Length;
                string actualSha = GetCachedSha256Hex(full);
                if ((mf.SizeBytes > 0 && sz != mf.SizeBytes) ||
                    (!string.IsNullOrWhiteSpace(mf.Sha256) && !string.Equals(actualSha, mf.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    allDllsPresent = false;
                    integrityMismatch = true;
                }
                totalBytes += sz;
                entries.Add(new OnnxRuntimeFileEntry(mf.FileName, full, sz, actualSha));
            }
        }

        if (File.Exists(_options.OnnxRuntimeManifestPath))
        {
            long mSz = new FileInfo(_options.OnnxRuntimeManifestPath).Length;
            totalBytes += mSz;
            entries.Add(new OnnxRuntimeFileEntry("manifest.json", _options.OnnxRuntimeManifestPath, mSz, string.Empty));
        }
        if (pretrainedExists)
        {
            totalBytes += modelBytes;
            entries.Add(new OnnxRuntimeFileEntry(Path.GetFileName(_options.PretrainedModelPath), _options.PretrainedModelPath, modelBytes, string.Empty));
        }

        string provider = manifest.Provider.ToLowerInvariant();
        string engine = allDllsPresent ? (provider == "directml" ? "onnxruntime-directml" : "onnxruntime-cpu") : "managed-fallback";

        return new OnnxRuntimeStatus(
            allDllsPresent, allDllsPresent ? provider : "corrupt", engine, manifest.Version, versionDir, null, null,
            pretrainedExists, _options.PretrainedModelPath, totalBytes, entries,
            allDllsPresent ? (pretrainedExists ? null : _lastAutoInstallDiagnostic) : (integrityMismatch
                ? "One or more runtime DLLs failed size or SHA-256 verification; run 'mby pdf runtime install --force'."
                : "One or more runtime DLLs are missing; run 'mby pdf runtime install --force'."));
    }

    private async Task<Result> DownloadAndValidatePretrainedModelAsync(
        Action<string>? onProgress, HttpClient? sharedHttp, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_options.OnnxModelsDirectory);
        string tempPart = Path.Combine(_options.OnnxModelsDirectory, $".doclayout-{Guid.NewGuid():N}.part");
        try
        {
            onProgress?.Invoke($"Downloading DocLayout-YOLO ONNX model ({OnnxModelProfile.PretrainedModelName})...");
            await RuntimePackageDownloader.DownloadToFileAsync(
                _options, _options.PretrainedModelDownloadUrl, tempPart, _options.AutoInstallConnectTimeout,
                _options.ExpectedPretrainedModelSha256, onProgress, "DocLayout-YOLO model", cancellationToken, sharedHttp);

            var inspected = await _onnxEngine.InspectAndValidateModelAsync(tempPart, cancellationToken);
            if (!inspected.IsSuccess) return inspected.Error!;

            File.Move(tempPart, _options.PretrainedModelPath, overwrite: true);
            return Result.Success();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return RuntimeErrors.InstallFailed($"Failed downloading pretrained model: {ex.Message}"); }
        finally { TryDeleteFileSilent(tempPart); }
    }

    private bool VerifyPretrainedModelOnDisk()
    {
        try
        {
            var fi = new FileInfo(_options.PretrainedModelPath);
            if (!fi.Exists || fi.Length < 12) return false;

            if (!string.IsNullOrWhiteSpace(_options.ExpectedPretrainedModelSha256))
            {
                string actualSha = GetCachedSha256Hex(_options.PretrainedModelPath);
                if (!string.Equals(actualSha, _options.ExpectedPretrainedModelSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            using var fs = new FileStream(_options.PretrainedModelPath, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: false);
            return OnnxProtobufCodec.TryParseOnnxModelProto(fs, _options.PretrainedModelPath, isBuiltIn: false).IsSuccess;
        }
        catch
        {
            return false;
        }
    }

    private static string GetCachedSha256Hex(string filePath)
    {
        var fi = new FileInfo(filePath);
        var key = (Path.GetFullPath(filePath), fi.Length, fi.LastWriteTimeUtc.Ticks);
        return Sha256Cache.GetOrAdd(key, static k => RuntimePackageDownloader.ComputeSha256Hex(k.Path));
    }

    private IDisposable? AcquireCrossProcessLock(CancellationToken cancellationToken, TimeSpan? waitTimeout = null)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        Semaphore? sem = null;
        try
        {
            string normalized = Path.GetFullPath(_options.AppDataDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
            string sha8 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..8];
            sem = new Semaphore(1, 1, $"Local\\Meloberry.PdfRuntimeInstall.{sha8}");
            long startTicks = waitTimeout.HasValue ? Environment.TickCount64 : 0;
            while (!sem.WaitOne(200))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (waitTimeout.HasValue &&
                    Environment.TickCount64 - startTicks >= waitTimeout.Value.TotalMilliseconds)
                {
                    sem.Dispose();
                    return null;
                }
            }
            var acquired = sem;
            sem = null;
            return new SemaphoreReleaser(acquired);
        }
        catch (OperationCanceledException)
        {
            sem?.Dispose();
            throw;
        }
        catch
        {
            sem?.Dispose();
            return null;
        }
    }

    private sealed class SemaphoreReleaser(Semaphore semaphore) : IDisposable
    {
        public void Dispose()
        {
            try { semaphore.Release(); } catch { }
            semaphore.Dispose();
        }
    }

    internal static bool IsPathInsideDirectory(string candidatePath, string rootDirectory) =>
        PathFileHelpers.IsPathInsideDirectory(candidatePath, rootDirectory);

    private static bool TryDeleteFileWithLockTracking(string path, List<string> pending)
    {
        try { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); return true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { pending.Add(path); return false; }
    }

    private void TryFlushPendingCleanup()
    {
        if (!File.Exists(PendingCleanupFilePath)) return;
        using var crossProcessLock = AcquireCrossProcessLock(CancellationToken.None, TimeSpan.FromSeconds(3));
        if (OperatingSystem.IsWindows() && crossProcessLock is null) return;
        TryFlushPendingCleanupCore();
    }

    private void TryFlushPendingCleanupCore()
    {
        try
        {
            if (!File.Exists(PendingCleanupFilePath)) return;
            var remaining = new List<string>();
            foreach (var line in File.ReadAllLines(PendingCleanupFilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string full = Path.GetFullPath(line.Trim());
                bool allowed = IsPathInsideDirectory(full, _options.OnnxRuntimeBaseDirectory) ||
                               IsPathInsideDirectory(full, _options.OnnxModelsDirectory);
                if (!allowed || !File.Exists(full)) continue;
                TryDeleteFileWithLockTracking(full, remaining);
            }

            if (remaining.Count == 0)
            {
                File.Delete(PendingCleanupFilePath);
                if (!File.Exists(_options.OnnxRuntimeManifestPath))
                {
                    TryDeleteDirectorySilent(_options.OnnxRuntimeRootDirectory);
                    TryDeleteEmptyParentChain(_options.OnnxRuntimeBaseDirectory, _options.AppDataDirectory);
                }
            }
            else
            {
                File.WriteAllLines(PendingCleanupFilePath, remaining);
            }
        }
        catch { }
    }

    private static void TryDeleteFileSilent(string path) => PathFileHelpers.TryDeleteFileSilent(path);
    private static void TryDeleteDirectorySilent(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { } }

    private static void TryDeleteEmptyParentChain(string dir, string stopAtParent)
    {
        try
        {
            string stopFull = Path.GetFullPath(stopAtParent);
            while (Directory.Exists(dir) &&
                   !string.Equals(Path.GetFullPath(dir), stopFull, StringComparison.OrdinalIgnoreCase) &&
                   !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir) ?? string.Empty;
                if (string.IsNullOrEmpty(dir)) break;
            }
        }
        catch { }
    }
}
