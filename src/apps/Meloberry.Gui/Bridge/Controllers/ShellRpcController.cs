using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ShellRpcController(
    IShellWindowBridge windowBridge,
    IHostMetadataProvider hostMetadataProvider,
    IActiveWorkspaceDirectory activeWorkspaceDirectory) : IRpcController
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
        "shell.host.info"
    ];

    public Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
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
            "shell.host.info" => Result<object?>.Success(new
            {
                metadata = hostMetadataProvider.GetMetadata(),
                activeWorkspaceDirectory = activeWorkspaceDirectory.ActiveDirectory
            }),
            _ => new Error("Rpc.MethodNotFound", $"Unsupported shell method '{method}'.", ErrorType.NotFound)
        };

        return Task.FromResult(result);
    }

    private static Result<object?> RunAction(Action action)
    {
        action();
        return Result<object?>.Success(new { ok = true });
    }
}
