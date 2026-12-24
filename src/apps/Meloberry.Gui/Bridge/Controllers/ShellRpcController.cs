using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Hosting;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ShellRpcController(
    IShellWindowBridge windowBridge,
    IHostMetadataProvider hostMetadataProvider,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    GetToolchainStatusHandler toolchainStatusHandler,
    IWorkspaceSignalWatcher? signalWatcher = null,
    IAssetPreviewHost? assetPreviewHost = null,
    GuiHostOptions? hostOptions = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "shell.window.minimize",
        "shell.window.maximize",
        "shell.window.close",
        "shell.window.drag",
        "shell.window.setTheme",
        "shell.dialog.openFile",
        "shell.dialog.saveFile",
        "shell.dialog.openFolder",
        "shell.openPath",
        "shell.file.download",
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
            "shell.window.settheme" => RunAction(() => windowBridge.SetTheme(RpcParams.GetString(parameters, "theme") ?? "berry")),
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
            "shell.file.download" => HandleDownloadFile(parameters),
            "shell.assets.map" => HandleMapAssets(parameters),
            "shell.host.info" => Result<object?>.Success(new
            {
                metadata = hostMetadataProvider.GetMetadata(),
                activeWorkspaceDirectory = activeWorkspaceDirectory.ActiveDirectory,
                workspaceSpecifiedByCli = !string.IsNullOrWhiteSpace(hostOptions?.InitialWorkspaceDirectory),
                watchedDirectory = signalWatcher?.WatchedDirectory,
                borderlessChrome = hostOptions?.BorderlessChrome ?? false,
                isMaximized = windowBridge.IsMaximized,
                defaultDownloadsDirectory = ResolveDefaultDownloadsDirectory()
            }),
            _ => new Error("Rpc.MethodNotFound", $"Unsupported shell method '{method}'.", ErrorType.NotFound)
        };

        return result;
    }

    private async Task<Result<object?>> HandleToolchainStatusAsync(CancellationToken cancellationToken)
    {
        var res = await toolchainStatusHandler.HandleAsync(cancellationToken);
        if (!res.IsSuccess)
            return res.Error!;

        var tc = res.Value;
        return Result<object?>.Success(new
        {
            cliInstalled = tc.CliInstalled,
            cliPath = tc.CliPath,
            melomgInstalled = tc.MelomgInstalled,
            melomgRuntimeReady = tc.MelomgRuntimeReady,
            melomgEngine = tc.MelomgEngine,
            melomgDiagnostic = tc.MelomgDiagnostic,
            melomgStatus = tc.MelomgStatus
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

    private static string ResolveDefaultDownloadsDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            return Path.Combine(userProfile, "Downloads");
        return Path.Combine(Path.GetTempPath(), "MeloberryDownloads");
    }

    private static Result<object?> HandleDownloadFile(JsonElement? parameters)
    {
        var sourceFilePath = RpcParams.GetString(parameters, "sourceFilePath");
        if (string.IsNullOrWhiteSpace(sourceFilePath))
            return RpcParams.MissingParam("sourceFilePath");

        if (!File.Exists(sourceFilePath))
            return new Error("Shell.FileNotFound", $"Source file '{sourceFilePath}' does not exist.", ErrorType.NotFound);

        var targetDirRaw = RpcParams.GetString(parameters, "targetDirectory");
        var targetDir = string.IsNullOrWhiteSpace(targetDirRaw)
            ? ResolveDefaultDownloadsDirectory()
            : Path.GetFullPath(targetDirRaw.Trim());

        try
        {
            Directory.CreateDirectory(targetDir);
            var desiredName = RpcParams.GetString(parameters, "fileName");
            if (string.IsNullOrWhiteSpace(desiredName))
                desiredName = Path.GetFileName(sourceFilePath);
            desiredName = Path.GetFileName(desiredName.Trim());
            if (string.IsNullOrWhiteSpace(desiredName))
                desiredName = "figure.png";

            var stem = Path.GetFileNameWithoutExtension(desiredName);
            var ext = Path.GetExtension(desiredName);
            var destPath = Path.Combine(targetDir, desiredName);
            int suffix = 1;
            while (File.Exists(destPath))
            {
                destPath = Path.Combine(targetDir, $"{stem} ({suffix++}){ext}");
            }

            File.Copy(sourceFilePath, destPath, overwrite: false);
            return Result<object?>.Success(new
            {
                path = destPath,
                directory = targetDir,
                fileName = Path.GetFileName(destPath)
            });
        }
        catch (Exception ex)
        {
            return new Error("Shell.DownloadFailed", $"Failed to save file to '{targetDir}': {ex.Message}", ErrorType.Failure);
        }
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
