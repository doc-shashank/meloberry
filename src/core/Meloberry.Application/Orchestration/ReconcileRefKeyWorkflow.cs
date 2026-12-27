using Meloberry.Application.Analytics;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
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
        IReadOnlyList<PendingSpecItem> pendingSpecs;
        if (session is null)
        {
            var doc = await workspaceRepository.LoadSessionDocumentAsync(workspaceId, cancellationToken);
            session = doc?.Session;
            pendingSpecs = doc?.PendingSpecs ?? [];
        }
        else
        {
            pendingSpecs = await workspaceRepository.GetPendingSpecsAsync(workspaceId, cancellationToken);
        }

        if (session is null)
            return 0;

        var mappings = new List<RefKeyIdentityMapping>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var comp in session.Components)
        {
            if (!comp.SupportsQuestions || comp.Quiz is null)
                continue;

            var topicTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : session.Name;
            foreach (var q in comp.Quiz.Questions)
            {
                seenIds.Add(q.Id);
                mappings.Add(new RefKeyIdentityMapping(
                    QuestionId: q.Id,
                    RefKey: q.RefKey,
                    ComponentId: comp.Id,
                    TopicTitle: topicTitle,
                    QuestionKind: Question.ToWireString(q.Type)));
            }
        }

        // Preserve SRS history for questions temporarily in PendingSpecs during GUI authoring
        var compTitleById = session.Components.ToDictionary(
            c => c.Id,
            c => !string.IsNullOrWhiteSpace(c.Title) ? c.Title : session.Name,
            StringComparer.OrdinalIgnoreCase);

        foreach (var pending in pendingSpecs)
        {
            if (!ContentTopicCatalog.IsQuizTopic(pending.Topic))
                continue;
            if (!seenIds.Add(pending.Id))
                continue;

            mappings.Add(new RefKeyIdentityMapping(
                QuestionId: pending.Id,
                RefKey: pending.RefKey,
                ComponentId: pending.ComponentId,
                TopicTitle: compTitleById.GetValueOrDefault(pending.ComponentId, session.Name),
                QuestionKind: pending.Topic));
        }

        if (mappings.Count == 0)
            return 0;

        return await reviewScheduleStore.ReconcileWorkspaceRefKeysAsync(workspaceId, mappings, cancellationToken);
    }
}
