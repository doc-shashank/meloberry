using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;

namespace Meloberry.Application.Drafting;

/// <summary>
/// Reverse-projects persisted <see cref="StudySession"/> workspaces into an editable
/// <see cref="WorkspaceDraft"/> storing canonical typed JSON spec payloads.
/// </summary>
public static class WorkspaceToDraftProjector
{
    public static WorkspaceDraft ProjectSession(
        StudySession session,
        string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(session);

        var components = new List<BlueprintComponent>(session.Components.Count);
        int articleNum = 0;
        int quizNum = 0;

        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            if (comp.Kind == ComponentKind.Article)
            {
                articleNum++;
                components.Add(ProjectArticleComponent(comp, comp.RefKey ?? $"a{articleNum}", articleNum));
            }
            else if (comp.Kind == ComponentKind.Quiz && comp.Quiz is not null)
            {
                quizNum++;
                components.Add(ProjectQuizComponent(comp.Quiz, comp.RefKey ?? $"q{quizNum}", comp.Title, quizNum));
            }
        }

        var snapshot = new WorkspaceDraftSnapshot(
            Title: string.IsNullOrWhiteSpace(session.Name) ? "Study Module" : session.Name.Trim(),
            Description: string.IsNullOrWhiteSpace(session.Description) ? null : session.Description.Trim(),
            WorkflowMode: DraftWorkflowMode.Direct,
            WorkingDirectory: workingDirectory,
            Components: components);

        return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: workingDirectory);
    }

    private static BlueprintComponent ProjectArticleComponent(SessionComponent comp, string id, int fallbackNumber)
    {
        var items = new List<BlueprintSpecInstance>(comp.ArticleBlocks.Count + comp.LinkCards.Count);
        var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
        {
            var topic = MapBlockKindToTopic(block.Kind);
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var subtype = block.Kind == ArticleBlockKind.Callout
                ? (block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl")
                : null;

            var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectBlockToDataObject(block));
            items.Add(new BlueprintSpecInstance(
                Id: !string.IsNullOrWhiteSpace(block.RefKey) ? block.RefKey : $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: subtype,
                Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: dataEl)));
        }

        foreach (var link in comp.LinkCards)
        {
            const string topic = "link";
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectLinkCardToDataObject(link));
            items.Add(new BlueprintSpecInstance(
                Id: !string.IsNullOrWhiteSpace(link.Id) ? link.Id : $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: null,
                Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: dataEl)));
        }

        var title = string.IsNullOrWhiteSpace(comp.Title) ? $"Article {fallbackNumber}" : comp.Title.Trim();
        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Article,
            Title: title,
            OrderedItems: items);
    }

    private static BlueprintComponent ProjectQuizComponent(Quiz quiz, string id, string? componentTitle, int fallbackNumber)
    {
        var items = new List<BlueprintSpecInstance>(quiz.Questions.Count);
        var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in quiz.Questions.OrderBy(q => q.Index))
        {
            var topic = Question.ToWireString(q.Type);
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectQuestionToDataObject(q));
            items.Add(new BlueprintSpecInstance(
                Id: !string.IsNullOrWhiteSpace(q.RefKey) ? q.RefKey : $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: InferQuestionSubtype(q),
                Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: dataEl)));
        }

        var title = !string.IsNullOrWhiteSpace(componentTitle)
            ? componentTitle.Trim()
            : (!string.IsNullOrWhiteSpace(quiz.Name) ? quiz.Name.Trim() : $"Quiz {fallbackNumber}");

        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Quiz,
            Title: title,
            OrderedItems: items);
    }

    private static string MapBlockKindToTopic(ArticleBlockKind kind) => kind switch
    {
        ArticleBlockKind.Image => "image",
        ArticleBlockKind.Callout => "callout",
        ArticleBlockKind.Table => "table",
        ArticleBlockKind.DiagramExplore => "diagram-explore",
        ArticleBlockKind.Reveal => "reveal",
        _ => "text"
    };

    private static string? InferQuestionSubtype(Question question)
    {
        if (question is McqQuestion mcq)
            return mcq.IsMultiCorrect ? "multi" : "single";
        if (question.Type == QuestionType.Differentiation &&
            PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var dp) &&
            !string.IsNullOrWhiteSpace(dp?.Mode))
            return dp.Mode;
        if (question.Type == QuestionType.RelabelImage &&
            PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) &&
            !string.IsNullOrWhiteSpace(rel?.Mode))
            return rel.Mode;
        if (question.Type == QuestionType.AssertionReason &&
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) &&
            !string.IsNullOrWhiteSpace(ar?.Scheme))
            return ar.Scheme;
        return null;
    }
}
