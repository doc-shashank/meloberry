using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Orchestration;

public sealed class WorkspacePackageStoreAdapter(IWorkspaceRepository workspaceRepository)
    : IPackageWorkspaceStore
{
    public Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default) =>
        workspaceRepository.CreateSessionAsync(session, cancellationToken);

    public Task CreateQuizAsync(Quiz quiz, CancellationToken cancellationToken = default) =>
        workspaceRepository.CreateQuizAsync(quiz, cancellationToken);
}
