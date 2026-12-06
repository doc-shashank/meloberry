using Meloberry.Application.Abstractions;

namespace Meloberry.Application.UseCases.Common;

internal static class TemporaryWorkspaceCleanup
{
    public static async Task CleanupImportedWorkspaceAsync(
        IWorkspaceRepository workspaceRepository,
        string? sessionId,
        string? quizId,
        string? tempDirectory)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            try { await workspaceRepository.DeleteSessionAsync(sessionId, CancellationToken.None); }
            catch { /* best effort cleanup */ }
        }
        else if (!string.IsNullOrWhiteSpace(quizId))
        {
            try { await workspaceRepository.DeleteQuizAsync(quizId, CancellationToken.None); }
            catch { /* best effort cleanup */ }
        }

        TryDeleteDirectory(tempDirectory);
    }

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
