using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Meloberry.Infrastructure.Verification;

internal sealed class HeadlessBrowserProcessHost : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stdoutDrainTask;
    private readonly Task<string> _stderrDrainTask;
    private readonly string _tempProfileDir;

    private HeadlessBrowserProcessHost(
        Process process,
        Task<string> stdoutDrainTask,
        Task<string> stderrDrainTask,
        string tempProfileDir)
    {
        _process = process;
        _stdoutDrainTask = stdoutDrainTask;
        _stderrDrainTask = stderrDrainTask;
        _tempProfileDir = tempProfileDir;
    }

    public static HeadlessBrowserProcessHost? TryLaunch(string browserPath, int cdpPort)
    {
        var tempProfileDir = Path.Combine(Path.GetTempPath(), $"mby_cdp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempProfileDir);

        var psi = new ProcessStartInfo
        {
            FileName = browserPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("--headless=new");
        psi.ArgumentList.Add("--disable-gpu");
        psi.ArgumentList.Add("--no-first-run");
        psi.ArgumentList.Add("--no-default-browser-check");
        psi.ArgumentList.Add("--disable-extensions");
        psi.ArgumentList.Add($"--remote-debugging-port={cdpPort}");
        psi.ArgumentList.Add($"--user-data-dir={tempProfileDir}");
        psi.ArgumentList.Add("--window-size=1280,900");
        psi.ArgumentList.Add("about:blank");

        var proc = Process.Start(psi);
        if (proc is null)
        {
            TryDeleteDirectory(tempProfileDir);
            return null;
        }

        var stdoutDrain = DrainStreamAsync(proc.StandardOutput, maxChars: 0);
        var stderrDrain = DrainStreamAsync(proc.StandardError, maxChars: 4096);
        return new HeadlessBrowserProcessHost(proc, stdoutDrain, stderrDrain, tempProfileDir);
    }

    public async Task<string?> WaitForCdpWebSocketUrlAsync(int cdpPort, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(800) };
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested && !_process.HasExited)
        {
            try
            {
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json/list", ct);
                using var doc = JsonDocument.Parse(json);
                foreach (var target in doc.RootElement.EnumerateArray())
                {
                    if (target.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        target.TryGetProperty("webSocketDebuggerUrl", out var ws))
                    {
                        var url = ws.GetString();
                        if (!string.IsNullOrWhiteSpace(url)) return url;
                    }
                }
            }
            catch
            {
            }
            await Task.Delay(120, ct);
        }
        return null;
    }

    public async Task<string> TryReadStderrSnippetAsync()
    {
        try
        {
            if (_process.HasExited)
                return await _stderrDrainTask.WaitAsync(TimeSpan.FromMilliseconds(500));
            if (_stderrDrainTask.IsCompleted)
                return await _stderrDrainTask;
        }
        catch
        {
        }
        return string.Empty;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
        }

        try { await _stdoutDrainTask.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None); } catch { }
        try { await _stderrDrainTask.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None); } catch { }
        _process.Dispose();
        TryDeleteDirectory(_tempProfileDir);
    }

    private static async Task<string> DrainStreamAsync(StreamReader reader, int maxChars)
    {
        var sb = maxChars > 0 ? new StringBuilder() : null;
        var buffer = new char[1024];
        try
        {
            while (true)
            {
                int read = await reader.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                if (sb is not null && sb.Length < maxChars)
                {
                    int take = Math.Min(read, maxChars - sb.Length);
                    sb.Append(buffer, 0, take);
                }
            }
        }
        catch
        {
        }
        return sb?.ToString() ?? string.Empty;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

internal static class BrowserExecutableLocator
{
    public static string? ResolveBrowserExecutable(out string? explicitEnvError)
    {
        explicitEnvError = null;
        var envPath = Environment.GetEnvironmentVariable("MBY_BROWSER_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            var trimmed = envPath.Trim();
            if (File.Exists(trimmed))
                return trimmed;

            explicitEnvError = $"Configured MBY_BROWSER_PATH '{trimmed}' does not exist or is not an executable file.";
            return null;
        }

        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.AddRange(
            [
                Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(localApp, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(localApp, "Google", "Chrome", "Application", "chrome.exe")
            ]);
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.AddRange(
            [
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Chromium.app/Contents/MacOS/Chromium"
            ]);
        }
        else
        {
            candidates.AddRange(
            [
                "/usr/bin/microsoft-edge",
                "/usr/bin/microsoft-edge-stable",
                "/usr/bin/google-chrome",
                "/usr/bin/google-chrome-stable",
                "/usr/bin/chromium",
                "/usr/bin/chromium-browser",
                "/snap/bin/chromium"
            ]);
        }

        var direct = candidates.FirstOrDefault(File.Exists);
        if (!string.IsNullOrWhiteSpace(direct))
            return direct;

        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            string[] pathNames = OperatingSystem.IsWindows()
                ? ["msedge.exe", "chrome.exe"]
                : ["microsoft-edge", "google-chrome", "chromium", "chromium-browser"];
            foreach (var entry in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                foreach (var name in pathNames)
                {
                    var candidate = Path.Combine(entry, name);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }

        return null;
    }
}
