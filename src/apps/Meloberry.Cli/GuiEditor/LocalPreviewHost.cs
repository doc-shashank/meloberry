using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.GuiEditor;

public sealed class LocalPreviewHost(
    ILocalWebHost localWebHost,
    IHostMetadataProvider metadataProvider) : ILocalPreviewHost
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public Task<int> ServeDirectoryAsync(
        string directoryPath,
        IConsole console,
        bool noWait,
        bool json = false,
        bool silent = false,
        CancellationToken cancellationToken = default) =>
        RunWebAppServerAsync(directoryPath, console, exitAfterFirstAnalysis: false, noWait, json, silent, cancellationToken);

    public Task<int> ServeForLiveAnalysisAsync(
        string directoryPath,
        IConsole console,
        bool noWait,
        bool json,
        CancellationToken cancellationToken = default) =>
        RunWebAppServerAsync(directoryPath, console, exitAfterFirstAnalysis: true, noWait, json, silent: false, cancellationToken);

    private async Task<int> RunWebAppServerAsync(
        string directoryPath,
        IConsole console,
        bool exitAfterFirstAnalysis,
        bool noWait,
        bool jsonOutput,
        bool silent,
        CancellationToken cancellationToken)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir) || !File.Exists(Path.Combine(fullDir, "index.html")))
        {
            return CliResultExtensions.WriteNotFoundError(
                console,
                "Analysis.TargetNotFound",
                $"WebApp directory '{directoryPath}' does not exist or is missing index.html.",
                jsonOutput);
        }

        if (noWait)
        {
            var noWaitPrefix = localWebHost.ReserveEphemeralPreviewUri().AbsoluteUri;
            if (jsonOutput)
            {
                WriteJsonEnvelope(console, new
                {
                    mode = exitAfterFirstAnalysis ? "live-analysis" : "preview",
                    url = noWaitPrefix,
                    root = fullDir
                });
            }
            else if (!silent)
            {
                var modeLabel = exitAfterFirstAnalysis ? "Live analysis capture ready" : "Preview ready";
                console.Out.WriteLine($"{modeLabel} at {noWaitPrefix} (root: '{fullDir}')");
            }

            return ExitCodes.Success;
        }

        Action<LiveAnalysisCapturedEvent>? onCaptured = exitAfterFirstAnalysis
            ? evt => WriteCapturedAnalysis(console, evt.Files, jsonOutput)
            : null;

        var startRes = await localWebHost.StartWebAppPreviewAsync(fullDir, exitAfterFirstAnalysis, onCaptured, cancellationToken);
        if (!startRes.IsSuccess)
            return startRes.ToExitCode(console, jsonOutput);

        await using var handle = startRes.Value;
        if (!silent)
        {
            console.Out.WriteLine(exitAfterFirstAnalysis
                ? $"Serving Meloberry WebApp at {handle.BaseUrl.AbsoluteUri} — complete the quiz and click 'Finish & Analyze' to capture results (Ctrl+C to cancel)..."
                : $"Serving Meloberry WebApp at {handle.BaseUrl.AbsoluteUri} — press Ctrl+C to stop.");
            console.Out.Flush();
        }

        await handle.Completion;
        return ExitCodes.Success;
    }

    public async Task<int> ServeLayoutEditorAsync(
        string targetType,
        IConsole console,
        bool noWait,
        bool json = false,
        bool silent = false,
        CancellationToken cancellationToken = default)
    {
        var targetRes = localWebHost.ResolveLayoutTarget(targetType);
        if (!targetRes.IsSuccess)
            return targetRes.ToExitCode(console, json);

        var (initialComponent, defaultProfile) = targetRes.Value;

        if (noWait)
        {
            var noWaitPrefix = localWebHost.ReserveEphemeralPreviewUri().AbsoluteUri;
            if (json)
                WriteJsonEnvelope(console, new { target = initialComponent, profile = defaultProfile, url = noWaitPrefix });
            else if (!silent)
                console.Out.WriteLine($"Component GUI Layout Editor ready for '{initialComponent}' at {noWaitPrefix}");

            return ExitCodes.Success;
        }

        var startRes = await localWebHost.StartLayoutEditorAsync(targetType, cancellationToken);
        if (!startRes.IsSuccess)
            return startRes.ToExitCode(console, json);

        await using var handle = startRes.Value;
        var toolMeta = metadataProvider.GetMetadata();

        if (!silent)
        {
            if (json)
            {
                WriteJsonEnvelope(console, new
                {
                    target = initialComponent,
                    profile = defaultProfile,
                    url = handle.BaseUrl.AbsoluteUri,
                    running = true
                });
            }
            else
            {
                console.Out.WriteLine(
                    $"Meloberry ({toolMeta.ExecutableName} v{toolMeta.Version}) Component GUI Layout Editor ({initialComponent}) running at {handle.BaseUrl.AbsoluteUri} — press Ctrl+C to stop.");
            }
            console.Out.Flush();
        }

        await handle.Completion;
        return ExitCodes.Success;
    }

    private static void WriteCapturedAnalysis(IConsole console, SavedAnalysisFiles files, bool jsonOutput)
    {
        if (jsonOutput)
        {
            WriteJsonEnvelope(console, new
            {
                jsonPath = files.JsonPath,
                markdownPath = files.MarkdownPath,
                report = files.Report
            });
            return;
        }

        console.Out.WriteLine();
        console.Out.WriteLine(files.Report.ToMarkdownReport());
        console.Out.WriteLine();
        console.Out.WriteLine($"Saved JSON:     {files.JsonPath}");
        console.Out.WriteLine($"Saved Markdown: {files.MarkdownPath}");
    }

    private static void WriteJsonEnvelope(IConsole console, object data) =>
        console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data }, JsonOptions));
}
