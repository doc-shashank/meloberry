namespace Meloberry.Application.Kernel;

internal static class TemporaryWorkspaceCleanup
{
    public static void TryDeleteDirectory(string? dir, IKernelDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(dir))
            return;

        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(TemporaryWorkspaceCleanup),
                $"Failed to delete temporary directory '{dir}'.",
                ex);
        }
    }
}
