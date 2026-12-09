using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Orchestration;

public sealed class WorkspaceExternalSessionPreviewProvider(IWorkspaceRepository workspaceRepository)
    : IExternalSessionPreviewProvider
{
    public async Task<StudySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var lookup = await workspaceRepository.FindSessionAsync(sessionId, cancellationToken);
        return lookup?.Session;
    }
}
