using Meloberry.Application.AgentBridge;

namespace Meloberry.Gui.Bridge.Controllers;

internal static class GuiControllerHelpers
{
    public static async Task<bool> GetPdfRuntimeReadyAsync(
        GetToolchainStatusHandler toolchainStatusHandler,
        CancellationToken cancellationToken)
    {
        var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
        return tcRes.IsSuccess && tcRes.Value.PdfRuntimeReady;
    }
}
