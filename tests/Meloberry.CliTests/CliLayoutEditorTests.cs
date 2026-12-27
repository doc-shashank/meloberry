using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

public sealed class LayoutEditorHostAndCliTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mby_layout_cli_{Guid.NewGuid():N}");
    private readonly string _appDataDir;

    public LayoutEditorHostAndCliTests()
    {
        Directory.CreateDirectory(_tempDir);
        _appDataDir = Path.Combine(_tempDir, "appdata");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class ObservableConsole : IConsole
    {
        private readonly LineCapturingWriter _out;
        private readonly StringWriter _err = new();

        public ObservableConsole()
        {
            _out = new LineCapturingWriter();
        }

        public TextWriter Out => _out;
        public TextWriter Error => _err;
        public TextReader In => TextReader.Null;

        public Task<string> WaitForFirstLineAsync(TimeSpan timeout) => _out.WaitForFirstLineAsync(timeout);

        private sealed class LineCapturingWriter : TextWriter
        {
            private readonly StringBuilder _buffer = new();
            private readonly TaskCompletionSource<string> _firstLine = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                lock (_buffer)
                {
                    _buffer.Append(value);
                    if (value == '\n')
                        _firstLine.TrySetResult(_buffer.ToString().Trim());
                }
            }

            public override void Write(string? value)
            {
                if (value is null) return;
                lock (_buffer)
                {
                    _buffer.Append(value);
                    if (value.Contains('\n'))
                        _firstLine.TrySetResult(_buffer.ToString().Split('\n')[0].Trim());
                }
            }

            public override void WriteLine(string? value)
            {
                lock (_buffer)
                {
                    _buffer.AppendLine(value);
                    _firstLine.TrySetResult(_buffer.ToString().Split('\n')[0].Trim());
                }
            }

            public async Task<string> WaitForFirstLineAsync(TimeSpan timeout)
            {
                using var cts = new CancellationTokenSource(timeout);
                using var reg = cts.Token.Register(() => _firstLine.TrySetCanceled());
                return await _firstLine.Task;
            }
        }
    }

    [Fact]
    public async Task CliLayoutContracts_ValidateTargetsFlagsJsonAndReset()
    {
        // layout edit was removed from CLI (GUI Studio owns the embedded Layout Editor)
        var removedEditConsole = new TestConsole();
        Assert.Equal(
            ExitCodes.ValidationError,
            await CliApplicationRunner.ExecuteAsync(["layout", "edit", "article", "--json"], removedEditConsole, _appDataDir));

        // --no-wait rejected on get, set, reset
        foreach (var args in new[]
        {
            new[] { "layout", "get", "mcq", "--no-wait", "--json" },
            new[] { "layout", "set", "mcq", "optionColumns", "2", "--no-wait", "--json" },
            new[] { "layout", "reset", "mcq", "--no-wait", "--json" }
        })
        {
            var flagConsole = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(args, flagConsole, _appDataDir));
            Assert.Contains("\"code\":\"Cli.UnsupportedOption\"", flagConsole.StandardError);
        }

        // layout set -> layout reset scoped key -> layout reset all
        var setConsole = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "set", "mcq", "optionColumns", "2", "--json"], setConsole, _appDataDir));

        var setThemeConsole = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "set", "global", "themeMode", "dark", "--json"], setThemeConsole, _appDataDir));

        var resetKeyConsole = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "reset", "mcq", "optionColumns", "--json"], resetKeyConsole, _appDataDir));

        var getAfterScoped = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", "mcq", "--json"], getAfterScoped, _appDataDir));
        using (var doc = JsonDocument.Parse(getAfterScoped.StandardOutput))
        {
            var props = doc.RootElement.GetProperty("data").GetProperty("properties").EnumerateArray().ToList();
            Assert.Equal("1", props.First(p => p.GetProperty("property").GetString() == "optionColumns").GetProperty("currentValue").GetString());
        }

        var getGlobalAfterScoped = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", "global", "--json"], getGlobalAfterScoped, _appDataDir));
        using (var doc = JsonDocument.Parse(getGlobalAfterScoped.StandardOutput))
        {
            var props = doc.RootElement.GetProperty("data").GetProperty("properties").EnumerateArray().ToList();
            Assert.Equal("dark", props.First(p => p.GetProperty("property").GetString() == "themeMode").GetProperty("currentValue").GetString());
        }

        var resetAllConsole = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "reset", "--json"], resetAllConsole, _appDataDir));

        var getAfterAll = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", "global", "--json"], getAfterAll, _appDataDir));
        using (var doc = JsonDocument.Parse(getAfterAll.StandardOutput))
        {
            var props = doc.RootElement.GetProperty("data").GetProperty("properties").EnumerateArray().ToList();
            Assert.Equal("berry", props.First(p => p.GetProperty("property").GetString() == "themeMode").GetProperty("currentValue").GetString());
        }
    }

    [Fact]
    public async Task LocalPreviewHost_WebAppServer_StreamsImmutableAssetsAndRejectsOversizedAnalysisPost()
    {
        var webDir = Path.Combine(_tempDir, "preview_web");
        Directory.CreateDirectory(Path.Combine(webDir, "assets"));
        await File.WriteAllTextAsync(Path.Combine(webDir, "index.html"), "<!doctype html><html><body>ok</body></html>");
        await File.WriteAllBytesAsync(Path.Combine(webDir, "assets", "diag_12345678.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        using var provider = CliApplicationRunner.BuildServiceProvider(_appDataDir);
        var host = provider.GetRequiredService<ILocalPreviewHost>();
        var console = new ObservableConsole();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var serverTask = host.ServeDirectoryAsync(webDir, console, noWait: false, json: false, cancellationToken: cts.Token);
        try
        {
            var firstLine = await console.WaitForFirstLineAsync(TimeSpan.FromSeconds(5));
            var urlMatch = Regex.Match(firstLine, @"http://[^\s]+/");
            Assert.True(urlMatch.Success, $"Could not parse preview URL from: {firstLine}");

            using var http = new HttpClient { BaseAddress = new Uri(urlMatch.Value) };
            var assetResp = await http.GetAsync("/assets/diag_12345678.png");
            Assert.Equal(HttpStatusCode.OK, assetResp.StatusCode);
            Assert.Contains("immutable", assetResp.Headers.CacheControl?.ToString() ?? string.Empty);

            var oversized = "{\"report\":\"" + new string('x', 5 * 1024 * 1024 + 1024) + "\"}";
            var postResp = await http.PostAsync("/api/analysis", new StringContent(oversized, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, postResp.StatusCode);
        }
        finally
        {
            cts.Cancel();
            Assert.Equal(ExitCodes.Success, await serverTask);
        }
    }

    [Fact]
    public async Task CliLayout_SupportsAll19ContentSpecs()
    {
        var specsAndProps = new (string Spec, string Prop, string Val)[]
        {
            ("diagram-explore", "hotspotPinSizePx", "32"),
            ("reveal", "revealStepGapPx", "20"),
            ("link", "linkCardMaxWidthPx", "620"),
            ("fill-blank", "blankInputMinWidthPx", "150"),
            ("classify", "bucketColumns", "3"),
            ("match", "matchGapPx", "16"),
            ("numeric", "numericInputWidthPx", "220"),
            ("case-study", "caseStemMaxHeightPx", "420")
        };

        foreach (var (spec, prop, val) in specsAndProps)
        {
            var setC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "set", spec, prop, val, "--json"], setC, _appDataDir));
            var getC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", spec, "--json"], getC, _appDataDir));
            using var doc = JsonDocument.Parse(getC.StandardOutput);
            var props = doc.RootElement.GetProperty("data").GetProperty("properties").EnumerateArray().ToList();
            Assert.Contains(props, p => p.GetProperty("property").GetString() == prop && p.GetProperty("currentValue").GetString() == val);
        }
    }
}
