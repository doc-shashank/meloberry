using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Hosting;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ShellRpcController(
    IShellWindowBridge windowBridge,
    IHostMetadataProvider hostMetadataProvider,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    GetToolchainStatusHandler toolchainStatusHandler,
    IAssetPreviewHost? assetPreviewHost = null,
    GuiHostOptions? hostOptions = null,
    IStoragePathProvider? storagePathProvider = null,
    IOpenSourceNoticeProvider? openSourceNoticeProvider = null,
    AssetPathConfinement? assetPathConfinement = null,
    ApprovedAssetPathRegistry? approvedAssetPaths = null) : IRpcController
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
        "shell.openFile",
        "shell.assets.map",
        "shell.host.info",
        "shell.toolchain.status",
        "shell.notices.get"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        if (method.Equals("shell.toolchain.status", StringComparison.OrdinalIgnoreCase))
            return await HandleToolchainStatusAsync(cancellationToken);

        if (method.Equals("shell.assets.map", StringComparison.OrdinalIgnoreCase))
            return await HandleMapAssetsAsync(parameters, cancellationToken);

        Result<object?> result = method.ToLowerInvariant() switch
        {
            "shell.window.minimize" => RunAction(windowBridge.Minimize),
            "shell.window.maximize" => Result<object?>.Success(new { maximized = windowBridge.ToggleMaximize() }),
            "shell.window.close" => RunAction(windowBridge.Close),
            "shell.window.drag" => RunAction(windowBridge.BeginDragMove),
            "shell.window.settheme" => RunAction(() => windowBridge.SetTheme(RpcParams.GetString(parameters, "theme") ?? "berry")),
            "shell.dialog.openfile" => HandleOpenFileDialog(parameters),
            "shell.dialog.savefile" => Result<object?>.Success(new
            {
                path = windowBridge.ShowSaveFileDialog(
                    RpcParams.GetString(parameters, "title"),
                    RpcParams.GetString(parameters, "filter"),
                    RpcParams.GetString(parameters, "defaultFileName"),
                    RpcParams.GetString(parameters, "initialDirectory") ?? activeWorkspaceDirectory.ActiveDirectory)
            }),
            "shell.dialog.openfolder" => HandleOpenFolderDialog(parameters),
            "shell.openpath" => HandleOpenPath(parameters),
            "shell.openfile" => HandleOpenFile(parameters),
            "shell.host.info" => Result<object?>.Success(new
            {
                metadata = hostMetadataProvider.GetMetadata(),
                activeWorkspaceDirectory = activeWorkspaceDirectory.ActiveDirectory,
                workspaceSpecifiedByCli = !string.IsNullOrWhiteSpace(hostOptions?.InitialWorkspaceDirectory),
                borderlessChrome = hostOptions?.BorderlessChrome ?? false,
                isMaximized = windowBridge.IsMaximized,
                defaultExportDirectory = ResolveDefaultExportDirectory(),
                uploadsDirectory = storagePathProvider?.UploadsDirectory
            }),
            "shell.notices.get" => HandleGetOpenSourceNotice(),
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
            pdfEngineAvailable = true,
            pdfRuntimeReady = tc.PdfRuntimeReady,
            pdfEngine = tc.PdfEngine,
            pdfDiagnostic = tc.PdfDiagnostic,
            pdfStatus = tc.PdfStatus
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

    private Result<object?> HandleOpenFile(JsonElement? parameters)
    {
        var path = RpcParams.GetString(parameters, "path");
        if (string.IsNullOrWhiteSpace(path))
            return RpcParams.MissingParam("path");

        if (!windowBridge.OpenFile(path))
            return new Error("Shell.FileOpenFailed", $"File '{path}' could not be opened with the system viewer.", ErrorType.Failure);

        return Result<object?>.Success(new { opened = true, path });
    }

    public static string ResolveDefaultExportDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            return Path.Combine(userProfile, "Downloads", "Meloberry");
        return Path.Combine(Path.GetTempPath(), "MeloberryExports");
    }

    private Result<object?> HandleOpenFileDialog(JsonElement? parameters)
    {
        var path = windowBridge.ShowOpenFileDialog(
            RpcParams.GetString(parameters, "title"),
            RpcParams.GetString(parameters, "filter"),
            RpcParams.GetString(parameters, "initialDirectory") ?? activeWorkspaceDirectory.ActiveDirectory);
        if (!string.IsNullOrWhiteSpace(path))
            approvedAssetPaths?.ApproveFile(path);
        return Result<object?>.Success(new { path });
    }

    private Result<object?> HandleOpenFolderDialog(JsonElement? parameters)
    {
        var path = windowBridge.ShowFolderDialog(RpcParams.GetString(parameters, "title"));
        if (!string.IsNullOrWhiteSpace(path))
            approvedAssetPaths?.ApproveDirectory(path);
        return Result<object?>.Success(new { path });
    }

    private async Task<Result<object?>> HandleMapAssetsAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        var directoryPath = RpcParams.GetString(parameters, "directoryPath");
        var filePaths = RpcParams.GetStringList(parameters, "filePaths");
        var singleFilePath = RpcParams.GetString(parameters, "filePath");

        if (string.IsNullOrWhiteSpace(directoryPath) && (filePaths is null || filePaths.Count == 0) && string.IsNullOrWhiteSpace(singleFilePath))
            return RpcParams.MissingParam("directoryPath");

        string? validatedDir = directoryPath;
        if (!string.IsNullOrWhiteSpace(directoryPath) && assetPathConfinement is not null)
        {
            var check = await assetPathConfinement.ValidatePathAsync(directoryPath, allowDirectory: true, allowTempPreview: true, cancellationToken);
            if (!check.IsSuccess) return check.Error!;
            validatedDir = check.Value;
        }

        string? validatedSingleFile = singleFilePath;
        if (!string.IsNullOrWhiteSpace(singleFilePath) && assetPathConfinement is not null)
        {
            var check = await assetPathConfinement.ValidatePathAsync(singleFilePath, allowDirectory: false, allowTempPreview: true, cancellationToken);
            if (!check.IsSuccess) return check.Error!;
            validatedSingleFile = check.Value;
        }

        List<(string OriginalKey, string ValidatedPath)>? validatedFileList = null;
        if (filePaths is not null)
        {
            validatedFileList = new List<(string, string)>(filePaths.Count);
            foreach (var f in filePaths)
            {
                if (assetPathConfinement is not null)
                {
                    var check = await assetPathConfinement.ValidatePathAsync(f, allowDirectory: false, allowTempPreview: true, cancellationToken);
                    if (!check.IsSuccess) return check.Error!;
                    validatedFileList.Add((f, check.Value));
                }
                else
                {
                    validatedFileList.Add((f, f));
                }
            }
        }

        string? baseUrl = null;
        if (!string.IsNullOrWhiteSpace(validatedDir))
            baseUrl = assetPreviewHost?.MapAssetDirectory(validatedDir);

        string? fileUrl = null;
        if (!string.IsNullOrWhiteSpace(validatedSingleFile))
            fileUrl = assetPreviewHost?.BuildAssetUrl(validatedSingleFile);

        Dictionary<string, string?>? mappedFiles = null;
        if (validatedFileList is not null)
        {
            mappedFiles = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (origKey, validPath) in validatedFileList)
                mappedFiles[origKey] = assetPreviewHost?.BuildAssetUrl(validPath);
        }

        return Result<object?>.Success(new
        {
            available = assetPreviewHost is not null,
            baseUrl,
            url = fileUrl,
            files = mappedFiles
        });
    }

    private Result<object?> HandleGetOpenSourceNotice()
    {
        var provider = openSourceNoticeProvider ?? new EmbeddedOpenSourceNoticeProvider();
        var doc = provider.GetNotice();
        return Result<object?>.Success(new
        {
            libraries = doc.Libraries,
            noticeText = doc.NoticeText
        });
    }

    private static Result<object?> RunAction(Action action)
    {
        action();
        return Result<object?>.Success(new { ok = true });
    }
}
