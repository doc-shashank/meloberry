using Meloberry.Application.Analytics;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Orchestration;

public sealed class ReconcileRefKeyWorkflow(
    IWorkspaceRepository workspaceRepository,
    IReviewScheduleStore reviewScheduleStore)
{
    public async Task<int> ReconcileWorkspaceAsync(
        string workspaceId,
        StudySession? resolvedSession = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return 0;

        var session = resolvedSession;
        if (session is null)
        {
            var found = await workspaceRepository.FindSessionAsync(workspaceId, cancellationToken);
            session = found?.Session;
        }

        if (session is null)
            return 0;

        var mappings = new List<RefKeyIdentityMapping>();
        foreach (var comp in session.Components)
        {
            if (comp.Kind != ComponentKind.Quiz || comp.Quiz is null)
                continue;

            var topicTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : session.Name;
            foreach (var q in comp.Quiz.Questions)
            {
                mappings.Add(new RefKeyIdentityMapping(
                    QuestionId: q.Id,
                    RefKey: q.RefKey,
                    ComponentId: comp.Id,
                    TopicTitle: topicTitle,
                    QuestionKind: Question.ToWireString(q.Type)));
            }
        }

        if (mappings.Count == 0)
            return 0;

        return await reviewScheduleStore.ReconcileWorkspaceRefKeysAsync(workspaceId, mappings, cancellationToken);
    }
}
