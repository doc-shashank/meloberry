using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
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
        int caseNum = 0;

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
            else if (comp.Kind == ComponentKind.CaseStudy)
            {
                caseNum++;
                components.Add(ProjectCaseStudyComponent(comp, comp.RefKey ?? $"case_{caseNum}", caseNum));
            }
        }

        var snapshot = new WorkspaceDraftSnapshot(
            Title: string.IsNullOrWhiteSpace(session.Name) ? WorkspaceDraft.DefaultTitle : session.Name.Trim(),
            Description: string.IsNullOrWhiteSpace(session.Description) ? null : session.Description.Trim(),
            WorkflowMode: DraftWorkflowMode.Direct,
            WorkingDirectory: workingDirectory,
            Components: components,
            Subject: session.Subject,
            Topic: session.Topic);

        return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: workingDirectory);
    }

    private static BlueprintComponent ProjectArticleComponent(SessionComponent comp, string id, int fallbackNumber)
    {
        var items = new List<BlueprintSpecInstance>(comp.ArticleBlocks.Count + comp.LinkCards.Count);
        var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
        {
            bool hasDesc = DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var descriptor);
            var topic = hasDesc ? descriptor.Topic : "text";
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var subtype = hasDesc ? descriptor.InferBlockSubtype(block) : null;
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
            bool hasDesc = DomainContentSpecRegistry.TryGetByQuestionType(q.Type, out var descriptor);
            var topic = hasDesc ? descriptor.Topic : Question.ToWireString(q.Type);
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var subtype = hasDesc ? descriptor.InferQuestionSubtype(q) : null;
            var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectQuestionToDataObject(q));
            items.Add(new BlueprintSpecInstance(
                Id: !string.IsNullOrWhiteSpace(q.RefKey) ? q.RefKey : $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: subtype,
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

    private static BlueprintComponent ProjectCaseStudyComponent(SessionComponent comp, string id, int fallbackNumber)
    {
        var items = new List<BlueprintSpecInstance>(comp.ArticleBlocks.Count + comp.LinkCards.Count + (comp.Quiz?.Questions.Count ?? 0));
        var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
        {
            bool hasDesc = DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var descriptor);
            var topic = hasDesc ? descriptor.Topic : "text";
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var subtype = hasDesc ? descriptor.InferBlockSubtype(block) : null;
            var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectBlockToDataObject(block));
            items.Add(new BlueprintSpecInstance(
                Id: !string.IsNullOrWhiteSpace(block.RefKey) ? block.RefKey : $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: subtype,
                Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: dataEl),
                StageIndex: block.StageIndex));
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

        if (comp.Quiz is not null)
        {
            foreach (var q in comp.Quiz.Questions.OrderBy(q => q.Index))
            {
                bool hasDesc = DomainContentSpecRegistry.TryGetByQuestionType(q.Type, out var descriptor);
                var topic = hasDesc ? descriptor.Topic : Question.ToWireString(q.Type);
                int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
                perTopicCounts[topic] = num;

                var subtype = hasDesc ? descriptor.InferQuestionSubtype(q) : null;
                var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectQuestionToDataObject(q));
                items.Add(new BlueprintSpecInstance(
                    Id: !string.IsNullOrWhiteSpace(q.RefKey) ? q.RefKey : $"{topic}_{num}",
                    Topic: topic,
                    InstanceNumber: num,
                    Subtype: subtype,
                    Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: dataEl),
                    StageIndex: q.StageIndex));
            }
        }

        var title = string.IsNullOrWhiteSpace(comp.Title) ? $"Case Study {fallbackNumber}" : comp.Title.Trim();
        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.CaseStudy,
            Title: title,
            OrderedItems: items);
    }
}
