using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

internal static class GuiControllerHelpers
{
    public static Result<string> ActivateWorkspaceWatch(
        IMutableWorkingDirectoryProvider workingDirectoryProvider,
        IWorkspaceSignalWatcher? signalWatcher,
        string workspacePath)
    {
        var setRes = workingDirectoryProvider.SetActiveDirectory(workspacePath);
        if (!setRes.IsSuccess)
            return setRes;

        signalWatcher?.Watch(setRes.Value);
        return setRes;
    }

    public static async Task<(bool MelomgInstalled, bool MelomgRuntimeReady)> GetMelomgFlagsAsync(
        GetToolchainStatusHandler toolchainStatusHandler,
        CancellationToken cancellationToken)
    {
        var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
        return tcRes.IsSuccess
            ? (tcRes.Value.MelomgInstalled, tcRes.Value.MelomgRuntimeReady)
            : (false, false);
    }
}
