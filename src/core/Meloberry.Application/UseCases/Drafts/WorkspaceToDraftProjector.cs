using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Payloads;
using Meloberry.Domain.Questions;
using Meloberry.Domain.Quizzes;
using Meloberry.Domain.Scaffolding;
using Meloberry.Domain.Sessions;

namespace Meloberry.Application.UseCases.Drafts;

/// <summary>
/// Reverse-projects persisted domain workspaces (<see cref="StudySession"/> or standalone <see cref="Quiz"/>)
/// into an editable <see cref="WorkspaceDraft"/> using canonical Markdown projection.
/// </summary>
public static class WorkspaceToDraftProjector
{
    public static WorkspaceDraft ProjectSession(
        StudySession session,
        string workingDirectory,
        BlueprintContainerKind? containerOverride = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var container = containerOverride ?? ResolveSessionContainer(session);
        var components = new List<BlueprintComponent>(session.Components.Count);
        int articleNum = 0;
        int quizNum = 0;

        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            if (comp.Kind == ComponentKind.Article)
            {
                articleNum++;
                components.Add(ProjectArticleComponent(comp, $"a{articleNum}", articleNum));
            }
            else if (comp.Kind == ComponentKind.Quiz && comp.Quiz is not null)
            {
                quizNum++;
                components.Add(ProjectQuizComponent(comp.Quiz, $"q{quizNum}", comp.Title, quizNum));
            }
        }

        var snapshot = new WorkspaceDraftSnapshot(
            Container: container,
            Title: string.IsNullOrWhiteSpace(session.Name) ? "Study Module" : session.Name.Trim(),
            Description: string.IsNullOrWhiteSpace(session.Description) ? null : session.Description.Trim(),
            WorkflowMode: DraftWorkflowMode.Direct,
            AuthoringFormat: DraftAuthoringFormat.MarkdownDirectory,
            WorkingDirectory: workingDirectory,
            Components: components);

        return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: workingDirectory);
    }

    public static WorkspaceDraft ProjectQuiz(Quiz quiz, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(quiz);

        var title = string.IsNullOrWhiteSpace(quiz.Name) ? "Study Quiz" : quiz.Name.Trim();
        var comp = ProjectQuizComponent(quiz, "q1", title, fallbackNumber: 1);

        var snapshot = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.StandaloneQuiz,
            Title: title,
            Description: string.IsNullOrWhiteSpace(quiz.Description) ? null : quiz.Description.Trim(),
            WorkflowMode: DraftWorkflowMode.Direct,
            AuthoringFormat: DraftAuthoringFormat.MarkdownDirectory,
            WorkingDirectory: workingDirectory,
            Components: [comp]);

        return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: workingDirectory);
    }

    private static BlueprintContainerKind ResolveSessionContainer(StudySession session)
    {
        if (session.Components.Count == 1 && session.Components[0].Kind == ComponentKind.Article)
            return BlueprintContainerKind.StandaloneArticle;

        return BlueprintContainerKind.Session;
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

            BlueprintContentSource content;
            if (block.Kind == ArticleBlockKind.Image)
            {
                content = new BlueprintContentSource(
                    Mode: BlueprintContentMode.ImageFile,
                    ImagePath: NormalizeRelativeAssetPath(block.ImagePath),
                    Caption: string.IsNullOrWhiteSpace(block.Caption) ? null : block.Caption.Trim(),
                    AltText: string.IsNullOrWhiteSpace(block.Alt) ? null : block.Alt.Trim());
            }
            else
            {
                var markdown = WorkspaceMarkdownProjector.ProjectBlockToMarkdown(block);
                content = new BlueprintContentSource(
                    Mode: BlueprintContentMode.RawText,
                    RawText: markdown);
            }

            items.Add(new BlueprintSpecInstance(
                Id: $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: subtype,
                Content: content));
        }

        foreach (var link in comp.LinkCards)
        {
            const string topic = "link";
            int num = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
            perTopicCounts[topic] = num;

            var markdown = WorkspaceMarkdownProjector.ProjectLinkCardToMarkdown(link);
            items.Add(new BlueprintSpecInstance(
                Id: $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: null,
                Content: new BlueprintContentSource(
                    Mode: BlueprintContentMode.RawText,
                    RawText: markdown)));
        }

        var title = string.IsNullOrWhiteSpace(comp.Title) ? $"Article {fallbackNumber}" : comp.Title.Trim();
        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Article,
            Title: title,
            Selections: [],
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

            var markdown = WorkspaceMarkdownProjector.ProjectQuestionToMarkdown(q);
            items.Add(new BlueprintSpecInstance(
                Id: $"{topic}_{num}",
                Topic: topic,
                InstanceNumber: num,
                Subtype: InferQuestionSubtype(q),
                Content: new BlueprintContentSource(
                    Mode: BlueprintContentMode.RawText,
                    RawText: markdown)));
        }

        var title = !string.IsNullOrWhiteSpace(componentTitle)
            ? componentTitle.Trim()
            : (!string.IsNullOrWhiteSpace(quiz.Name) ? quiz.Name.Trim() : $"Quiz {fallbackNumber}");

        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Quiz,
            Title: title,
            Selections: [],
            OrderedItems: items);
    }

    private static string MapBlockKindToTopic(ArticleBlockKind kind) => kind switch
    {
        ArticleBlockKind.Text => "text",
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
            return mcq.IsMultiCorrect ? "multi" : null;

        if (question.Type == QuestionType.Differentiation &&
            Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var diff) &&
            !string.IsNullOrWhiteSpace(diff?.Mode))
        {
            return diff.Mode;
        }

        if (question.Type == QuestionType.RelabelImage &&
            Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) &&
            !string.IsNullOrWhiteSpace(rel?.Mode))
        {
            return rel.Mode;
        }

        return null;
    }

    private static string? NormalizeRelativeAssetPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        var normalized = rawPath.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized;
    }
}
