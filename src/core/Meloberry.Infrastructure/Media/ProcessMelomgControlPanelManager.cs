using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Singleton lifecycle manager for a long-lived <c>melomg.exe config ui --json</c> subprocess,
/// keeping Meloberry decoupled from in-process Melomg / WinRT assemblies while serving the
/// embedded Melomg Settings Control Panel over loopback HTTP.
/// </summary>
public sealed class ProcessMelomgControlPanelManager(
    MeloberryStorageOptions storageOptions,
    IWorkingDirectoryProvider workingDirectoryProvider) : IMelomgControlPanelManager
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private string? _activeUrl;
    private bool _disposed;

    public async Task<Result<MelomgControlPanelSessionDto>> OpenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_disposed)
                return new Error("Melomg.ControlPanelDisposed", "MELOMG Control Panel manager has been disposed.", ErrorType.Failure);

            if (_process is { HasExited: false } && !string.IsNullOrWhiteSpace(_activeUrl))
                return new MelomgControlPanelSessionDto(_activeUrl, true);

            CleanupProcessLocked();

            var exe = ProcessMelomgAdapter.ResolveExecutablePath(
                storageOptions.MelomgExecutablePath,
                AppContext.BaseDirectory,
                Environment.GetEnvironmentVariable("MELOMG_EXE"),
                Environment.GetEnvironmentVariable("PATH"));

            if (string.IsNullOrWhiteSpace(exe))
            {
                return new Error(
                    "PdfExtraction.Unavailable",
                    "melomg.exe was not found beside Meloberry.exe, in sibling MELOMG folder, or on PATH. Install the MELOMG package or set MELOMG_EXE.",
                    ErrorType.NotFound);
            }

            var workDir = workingDirectoryProvider.GetCurrentDirectory();
            if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
                workDir = AppContext.BaseDirectory;

            var appDataDir = Path.Combine(storageOptions.AppDataDirectory, "melomg");
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("config");
            psi.ArgumentList.Add("ui");
            psi.ArgumentList.Add("--json");
            psi.ArgumentList.Add("--app-data");
            psi.ArgumentList.Add(appDataDir);

            var proc = new Process { StartInfo = psi };
            try
            {
                if (!proc.Start())
                {
                    proc.Dispose();
                    return new Error("Melomg.ProcessStartFailed", $"Failed to launch '{exe}'.", ErrorType.Failure);
                }
            }
            catch (Exception ex)
            {
                proc.Dispose();
                return new Error("Melomg.ProcessStartFailed", $"Failed to launch '{exe}': {ex.Message}", ErrorType.Failure);
            }

            var stderrBuf = new StringBuilder();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardError.ReadLineAsync() is { } errLine)
                    {
                        lock (stderrBuf)
                        {
                            if (stderrBuf.Length < 8192)
                                stderrBuf.AppendLine(errLine);
                        }
                    }
                }
                catch { }
            });

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            string? url = null;
            string? lastError = null;
            try
            {
                while (!timeoutCts.IsCancellationRequested)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token);
                    if (line is null)
                        break;

                    var trimmed = line.Trim();
                    if (!trimmed.StartsWith('{'))
                        continue;

                    var parsed = ProcessMelomgAdapter.ParseMelomgEnvelope(trimmed, string.Empty, 0);
                    if (parsed.IsSuccess)
                    {
                        if (parsed.Value.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in parsed.Value.EnumerateObject())
                            {
                                if (string.Equals(prop.Name, "url", StringComparison.OrdinalIgnoreCase) &&
                                    prop.Value.ValueKind == JsonValueKind.String)
                                {
                                    url = prop.Value.GetString();
                                    break;
                                }
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(url))
                            break;
                    }
                    else
                    {
                        lastError = parsed.Error!.Description;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = "Timed out waiting for MELOMG Control Panel to start.";
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
                proc.Dispose();

                string stderrSnapshot;
                lock (stderrBuf) { stderrSnapshot = stderrBuf.ToString().Trim(); }
                if (string.IsNullOrWhiteSpace(lastError) && !string.IsNullOrWhiteSpace(stderrSnapshot))
                {
                    var parsedErr = ProcessMelomgAdapter.ParseMelomgEnvelope(string.Empty, stderrSnapshot, 1);
                    lastError = parsedErr.IsSuccess ? stderrSnapshot : parsedErr.Error!.Description;
                }
                return new Error(
                    "Melomg.ControlPanelStartFailed",
                    lastError ?? "MELOMG Control Panel exited without reporting a localhost URL.",
                    ErrorType.Failure);
            }

            // Drain any remaining stdout lines in background so the child process never blocks on stdout.
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardOutput.ReadLineAsync() is not null) { }
                }
                catch { }
            });

            _process = proc;
            _activeUrl = url;
            return new MelomgControlPanelSessionDto(url, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Result<bool>> CloseAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            bool hadActive = _process is not null || !string.IsNullOrWhiteSpace(_activeUrl);
            CleanupProcessLocked();
            ProcessMelomgAdapter.InvalidateRuntimeStatusCache();
            return hadActive;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _gate.Wait(TimeSpan.FromSeconds(2));
            try
            {
                CleanupProcessLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
            CleanupProcessLocked();
        }
        _gate.Dispose();
    }

    private void CleanupProcessLocked()
    {
        var proc = _process;
        _process = null;
        _activeUrl = null;
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
        try { proc.Dispose(); } catch { }
    }
}
