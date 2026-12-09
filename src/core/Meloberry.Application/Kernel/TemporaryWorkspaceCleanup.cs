namespace Meloberry.Application.Kernel;

internal static class TemporaryWorkspaceCleanup
{
    public static void TryDeleteDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
            return;

        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }
}
