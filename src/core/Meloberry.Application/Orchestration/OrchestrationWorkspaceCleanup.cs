using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;

namespace Meloberry.Application.Orchestration;

internal static class OrchestrationWorkspaceCleanup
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

        TemporaryWorkspaceCleanup.TryDeleteDirectory(tempDirectory);
    }
}
