using Meloberry.Application.AgentBridge;
using Meloberry.Domain.Kernel;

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

    public static Result<string> TryEnsureExportDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
        {
            return new Error(
                "Export.InvalidOutputDirectory",
                "Export directory path is empty or contains invalid characters.",
                ErrorType.Validation);
        }

        try
        {
            var full = Path.GetFullPath(rawPath.Trim());
            Directory.CreateDirectory(full);
            return Result<string>.Success(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Error(
                "Export.InvalidOutputDirectory",
                $"Export directory '{rawPath}' is not a valid path: {ex.Message}",
                ErrorType.Validation);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Error(
                "Export.InvalidOutputDirectory",
                $"Could not create or access export directory '{rawPath}': {ex.Message}",
                ErrorType.Validation);
        }
    }
}
