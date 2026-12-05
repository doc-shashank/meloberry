using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Gui.Hosting;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ShellRpcController(
    IShellWindowBridge windowBridge,
    IHostMetadataProvider hostMetadataProvider,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceSignalWatcher? signalWatcher = null,
    IAssetPreviewHost? assetPreviewHost = null,
    GuiHostOptions? hostOptions = null,
    IWorkspaceAgentBridgeWriter? agentBridgeWriter = null,
    IPdfFigureExtractionPort? pdfExtraction = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "shell.window.minimize",
        "shell.window.maximize",
        "shell.window.close",
        "shell.window.drag",
        "shell.dialog.openFile",
        "shell.dialog.saveFile",
        "shell.dialog.openFolder",
        "shell.openPath",
        "shell.assets.map",
        "shell.host.info",
        "shell.toolchain.status"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        if (method.Equals("shell.toolchain.status", StringComparison.OrdinalIgnoreCase))
            return await HandleToolchainStatusAsync(cancellationToken);

        Result<object?> result = method.ToLowerInvariant() switch
        {
            "shell.window.minimize" => RunAction(windowBridge.Minimize),
            "shell.window.maximize" => Result<object?>.Success(new { maximized = windowBridge.ToggleMaximize() }),
            "shell.window.close" => RunAction(windowBridge.Close),
            "shell.window.drag" => RunAction(windowBridge.BeginDragMove),
            "shell.dialog.openfile" => Result<object?>.Success(new
            {
                path = windowBridge.ShowOpenFileDialog(
                    RpcParams.GetString(parameters, "title"),
                    RpcParams.GetString(parameters, "filter"),
                    RpcParams.GetString(parameters, "initialDirectory") ?? activeWorkspaceDirectory.ActiveDirectory)
            }),
            "shell.dialog.savefile" => Result<object?>.Success(new
            {
                path = windowBridge.ShowSaveFileDialog(
                    RpcParams.GetString(parameters, "title"),
                    RpcParams.GetString(parameters, "filter"),
                    RpcParams.GetString(parameters, "defaultFileName"),
                    RpcParams.GetString(parameters, "initialDirectory") ?? activeWorkspaceDirectory.ActiveDirectory)
            }),
            "shell.dialog.openfolder" => Result<object?>.Success(new
            {
                path = windowBridge.ShowFolderDialog(RpcParams.GetString(parameters, "title"))
            }),
            "shell.openpath" => HandleOpenPath(parameters),
            "shell.assets.map" => HandleMapAssets(parameters),
            "shell.host.info" => Result<object?>.Success(new
            {
                metadata = hostMetadataProvider.GetMetadata(),
                activeWorkspaceDirectory = activeWorkspaceDirectory.ActiveDirectory,
                watchedDirectory = signalWatcher?.WatchedDirectory,
                borderlessChrome = hostOptions?.BorderlessChrome ?? false,
                isMaximized = windowBridge.IsMaximized
            }),
            _ => new Error("Rpc.MethodNotFound", $"Unsupported shell method '{method}'.", ErrorType.NotFound)
        };

        return result;
    }

    private async Task<Result<object?>> HandleToolchainStatusAsync(CancellationToken cancellationToken)
    {
        var cliPath = agentBridgeWriter?.ResolveCliExecutablePath();
        bool cliInstalled = !string.IsNullOrWhiteSpace(cliPath);

        bool melomgInstalled = false;
        bool melomgRuntimeReady = false;
        string melomgEngine = "unavailable";
        string? melomgDiagnostic = null;

        if (pdfExtraction is not null)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(cancellationToken);
            if (statusRes.IsSuccess)
            {
                var st = statusRes.Value;
                melomgInstalled = pdfExtraction.IsAvailable &&
                    !string.Equals(st.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
                melomgRuntimeReady = melomgInstalled && st.IsInstalled && st.PretrainedModelInstalled;
                melomgEngine = st.ActiveInferenceEngine;
                melomgDiagnostic = st.DiagnosticMessage;
            }
            else
            {
                melomgDiagnostic = statusRes.Error?.Description;
            }
        }

        return Result<object?>.Success(new
        {
            cliInstalled,
            cliPath,
            melomgInstalled,
            melomgRuntimeReady,
            melomgEngine,
            melomgDiagnostic
        });
    }

    private Result<object?> HandleOpenPath(JsonElement? parameters)
    {
        var path = RpcParams.GetString(parameters, "path");
        if (string.IsNullOrWhiteSpace(path))
            return RpcParams.MissingParam("path");

        if (!windowBridge.OpenInExplorer(path))
            return new Error("Shell.PathNotFound", $"Path '{path}' does not exist and could not be opened.", ErrorType.NotFound);

        return Result<object?>.Success(new { opened = true, path });
    }

    private Result<object?> HandleMapAssets(JsonElement? parameters)
    {
        var directoryPath = RpcParams.GetString(parameters, "directoryPath");
        var filePaths = RpcParams.GetStringList(parameters, "filePaths");
        var singleFilePath = RpcParams.GetString(parameters, "filePath");

        if (string.IsNullOrWhiteSpace(directoryPath) && (filePaths is null || filePaths.Count == 0) && string.IsNullOrWhiteSpace(singleFilePath))
            return RpcParams.MissingParam("directoryPath");

        string? baseUrl = null;
        if (!string.IsNullOrWhiteSpace(directoryPath))
            baseUrl = assetPreviewHost?.MapAssetDirectory(directoryPath);

        string? fileUrl = null;
        if (!string.IsNullOrWhiteSpace(singleFilePath))
            fileUrl = assetPreviewHost?.BuildAssetUrl(singleFilePath);

        Dictionary<string, string?>? mappedFiles = null;
        if (filePaths is not null)
        {
            mappedFiles = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in filePaths)
                mappedFiles[f] = assetPreviewHost?.BuildAssetUrl(f);
        }

        return Result<object?>.Success(new
        {
            available = assetPreviewHost is not null,
            baseUrl,
            url = fileUrl,
            files = mappedFiles
        });
    }

    private static Result<object?> RunAction(Action action)
    {
        action();
        return Result<object?>.Success(new { ok = true });
    }
}
