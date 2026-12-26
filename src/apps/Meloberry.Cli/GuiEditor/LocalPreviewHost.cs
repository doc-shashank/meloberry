using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.WebApp;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.GuiEditor;

public sealed class LocalPreviewHost(
    ILocalWebHost localWebHost,
    ILayoutEditorHost layoutEditorHost,
    IHostMetadataProvider metadataProvider) : ILocalPreviewHost
{
    public Task<int> ServeDirectoryAsync(
        string directoryPath,
        IConsole console,
        bool noWait,
        bool json = false,
        bool silent = false,
        CancellationToken cancellationToken = default,
        object? extraMetadata = null) =>
        RunWebAppServerAsync(directoryPath, console, exitAfterFirstAnalysis: false, noWait, json, silent, extraMetadata, cancellationToken);

    public Task<int> ServeForLiveAnalysisAsync(
        string directoryPath,
        IConsole console,
        bool noWait,
        bool json,
        bool silent = false,
        CancellationToken cancellationToken = default) =>
        RunWebAppServerAsync(directoryPath, console, exitAfterFirstAnalysis: true, noWait, json, silent, extraMetadata: null, cancellationToken);

    private async Task<int> RunWebAppServerAsync(
        string directoryPath,
        IConsole console,
        bool exitAfterFirstAnalysis,
        bool noWait,
        bool jsonOutput,
        bool silent,
        object? extraMetadata,
        CancellationToken cancellationToken)
    {
        var fullInput = Path.GetFullPath(directoryPath);
        bool isSingleFile = File.Exists(fullInput) &&
            (fullInput.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
             fullInput.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

        string fullDir;
        string serveTarget;
        if (isSingleFile)
        {
            fullDir = Path.GetDirectoryName(fullInput)!;
            serveTarget = fullInput;
        }
        else
        {
            fullDir = fullInput;
            serveTarget = fullDir;
            if (!Directory.Exists(fullDir) || !File.Exists(Path.Combine(fullDir, "index.html")))
            {
                return CliResultExtensions.WriteNotFoundError(
                    console,
                    "Analytics.TargetNotFound",
                    $"WebApp directory '{directoryPath}' does not exist or is missing index.html.",
                    jsonOutput);
            }
        }

        if (noWait)
        {
            var noWaitPrefix = localWebHost.ReserveEphemeralPreviewUri().AbsoluteUri;
            if (jsonOutput)
            {
                WriteJsonEnvelope(console, MergePreviewMetadata(
                    extraMetadata,
                    mode: exitAfterFirstAnalysis ? "live-analysis" : "preview",
                    url: noWaitPrefix,
                    root: isSingleFile ? fullInput : fullDir,
                    running: null));
            }
            else if (!silent)
            {
                var modeLabel = exitAfterFirstAnalysis ? "Live analysis capture ready" : "Preview ready";
                console.Out.WriteLine($"{modeLabel} at {noWaitPrefix} (root: '{(isSingleFile ? fullInput : fullDir)}')");
            }

            return ExitCodes.Success;
        }

        bool captured = false;
        Action<LiveAnalysisCapturedEvent>? onCaptured = exitAfterFirstAnalysis
            ? evt =>
            {
                captured = true;
                WriteCapturedAnalysis(console, evt.Files, jsonOutput);
            }
            : null;

        var startRes = await localWebHost.StartWebAppPreviewAsync(serveTarget, exitAfterFirstAnalysis, onCaptured, cancellationToken);
        if (!startRes.IsSuccess)
            return startRes.ToExitCode(console, jsonOutput);

        await using var handle = startRes.Value;
        if (!silent)
        {
            if (jsonOutput)
            {
                if (exitAfterFirstAnalysis)
                {
                    console.Error.WriteLine($"Serving Meloberry WebApp at {handle.BaseUrl.AbsoluteUri} — complete the quiz and click 'Finish & Analyze' to capture results (Ctrl+C to cancel)...");
                    console.Error.Flush();
                }
                else
                {
                    WriteJsonEnvelope(console, MergePreviewMetadata(
                        extraMetadata,
                        mode: "preview",
                        url: handle.BaseUrl.AbsoluteUri,
                        root: isSingleFile ? fullInput : fullDir,
                        running: true));
                }
            }
            else
            {
                console.Out.WriteLine(exitAfterFirstAnalysis
                    ? $"Serving Meloberry WebApp at {handle.BaseUrl.AbsoluteUri} — complete the quiz and click 'Finish & Analyze' to capture results (Ctrl+C to cancel)..."
                    : $"Serving Meloberry WebApp at {handle.BaseUrl.AbsoluteUri} — press Ctrl+C to stop.");
                console.Out.Flush();
            }
        }

        await handle.Completion;
        if (exitAfterFirstAnalysis && !captured)
        {
            return Meloberry.Domain.Kernel.Result.Failure(new Meloberry.Domain.Kernel.Error(
                "Analytics.Cancelled",
                "Live analysis was cancelled before results were captured.",
                Meloberry.Domain.Kernel.ErrorType.Failure))
                .ToExitCode(console, jsonOutput);
        }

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
        var targetRes = layoutEditorHost.ResolveLayoutTarget(targetType);
        if (!targetRes.IsSuccess)
            return targetRes.ToExitCode(console, json);

        var (initialComponent, defaultProfile) = targetRes.Value;

        if (noWait)
        {
            var noWaitPrefix = layoutEditorHost.ReserveEphemeralPreviewUri().AbsoluteUri;
            if (json)
                WriteJsonEnvelope(console, new { target = initialComponent, profile = defaultProfile, url = noWaitPrefix });
            else if (!silent)
                console.Out.WriteLine($"Component GUI Layout Editor ready for '{initialComponent}' at {noWaitPrefix}");

            return ExitCodes.Success;
        }

        var startRes = await layoutEditorHost.StartLayoutEditorAsync(targetType, cancellationToken);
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

    private static void WriteCapturedAnalysis(IConsole console, CapturedAnalysisResult files, bool jsonOutput)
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
        console.Out.WriteLine(files.MarkdownReport);
        console.Out.WriteLine();
        console.Out.WriteLine($"Saved JSON:     {files.JsonPath}");
        console.Out.WriteLine($"Saved Markdown: {files.MarkdownPath}");
    }

    private static object MergePreviewMetadata(object? extraMetadata, string mode, string url, string root, bool? running)
    {
        var obj = new System.Text.Json.Nodes.JsonObject();
        if (extraMetadata is not null)
        {
            var extraNode = JsonSerializer.SerializeToNode(extraMetadata, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
            if (extraNode is System.Text.Json.Nodes.JsonObject extraObj)
            {
                foreach (var kv in extraObj)
                    obj[kv.Key] = kv.Value?.DeepClone();
            }
        }
        obj["mode"] = mode;
        obj["url"] = url;
        obj["root"] = root;
        if (running.HasValue)
            obj["running"] = running.Value;
        return obj;
    }

    private static void WriteJsonEnvelope(IConsole console, object data) =>
        console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull));
}
