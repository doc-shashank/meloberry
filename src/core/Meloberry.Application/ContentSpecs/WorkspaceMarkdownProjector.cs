using System.Text;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

/// <summary>
/// Projects persisted sessions, components, blocks, quizzes, and questions back into canonical
/// Modular Markdown compatible with <c>mby build</c> round-tripping via <see cref="ContentSpecRegistry"/>.
/// </summary>
public static class WorkspaceMarkdownProjector
{
    public static Dictionary<string, string> ProjectSessionToFiles(StudySession session)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>(session.Components.Count);

        foreach (var comp in session.Components)
        {
            var slug = RefKeyValidator.Slugify(comp.RefKey ?? comp.Title ?? string.Empty, comp.Kind == ComponentKind.Article ? $"article_{comp.Index}" : $"quiz_{comp.Index}");
            var fileName = $"{comp.Index:D2}_{slug}.md";
            order.Add(fileName);
            files[fileName] = ProjectComponentToMarkdown(comp);
        }

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine("kind: session");
        if (!string.IsNullOrWhiteSpace(session.Name))
            sb.AppendLine($"title: {SpecModuleHelpers.YamlQuote(session.Name)}");
        if (!string.IsNullOrWhiteSpace(session.Description))
            SpecModuleHelpers.AppendYamlField(sb, "", "description", session.Description);
        if (order.Count > 0)
        {
            sb.AppendLine("order:");
            foreach (var f in order)
                sb.AppendLine($"  - {f}");
        }
        sb.AppendLine("---");
        files["_session.md"] = sb.ToString();
        return files;
    }

    public static Dictionary<string, string> ProjectQuizToFiles(Quiz quiz)
    {
        var slug = RefKeyValidator.Slugify(quiz.Name, "quiz");
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [$"{slug}.md"] = ProjectQuizToMarkdown(quiz, isStandalone: true, layoutOverrides: null, refKey: null)
        };
    }

    public static string ProjectComponentToMarkdown(SessionComponent component)
    {
        if (component.Kind == ComponentKind.Quiz && component.Quiz is not null)
            return ProjectQuizToMarkdown(component.Quiz, isStandalone: false, component.LayoutOverrides, component.RefKey, component.Title);

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine("kind: article");
        if (!string.IsNullOrWhiteSpace(component.Title))
            sb.AppendLine($"title: {SpecModuleHelpers.YamlQuote(component.Title)}");
        if (!string.IsNullOrWhiteSpace(component.RefKey))
            sb.AppendLine($"ref: {component.RefKey}");
        AppendLayoutFrontmatter(sb, component.LayoutOverrides);
        sb.AppendLine("---");
        sb.AppendLine();

        var chunks = new List<string>();
        foreach (var block in component.ArticleBlocks)
            chunks.Add(ProjectBlockToMarkdown(block));
        foreach (var link in component.LinkCards)
            chunks.Add(ProjectLinkCardToMarkdown(link));

        sb.Append(string.Join("\n\n", chunks));
        if (chunks.Count > 0) sb.AppendLine();
        return sb.ToString();
    }

    public static string ProjectQuizToMarkdown(
        Quiz quiz,
        bool isStandalone,
        IReadOnlyDictionary<string, string>? layoutOverrides,
        string? refKey,
        string? componentTitle = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine("kind: quiz");
        sb.AppendLine($"quizType: {quiz.Type.ToString().ToLowerInvariant()}");
        if (isStandalone)
        {
            if (!string.IsNullOrWhiteSpace(quiz.Name))
                sb.AppendLine($"title: {SpecModuleHelpers.YamlQuote(quiz.Name)}");
            if (!string.IsNullOrWhiteSpace(quiz.Description))
                SpecModuleHelpers.AppendYamlField(sb, "", "description", quiz.Description);
        }
        else if (!string.IsNullOrWhiteSpace(componentTitle))
        {
            sb.AppendLine($"title: {SpecModuleHelpers.YamlQuote(componentTitle)}");
        }
        if (!string.IsNullOrWhiteSpace(refKey))
            sb.AppendLine($"ref: {refKey}");
        AppendLayoutFrontmatter(sb, layoutOverrides);
        sb.AppendLine("---");
        sb.AppendLine();

        var chunks = quiz.Questions.Select(q => ProjectQuestionToMarkdown(q)).ToList();
        sb.Append(string.Join("\n\n", chunks));
        if (chunks.Count > 0) sb.AppendLine();
        return sb.ToString();
    }

    public static string ProjectBlockToMarkdown(ArticleBlock block) =>
        ContentSpecRegistry.Default.TryGetByBlockKind(block.Kind, out var module)
            ? module.ProjectBlockMarkdown(block)
            : block.TextContent ?? string.Empty;

    public static string ProjectLinkCardToMarkdown(ArticleLinkCard link)
    {
        var attrs = new List<string> { $"id=\"{SpecModuleHelpers.EscapeAttr(link.Id)}\"" };
        if (!string.IsNullOrWhiteSpace(link.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(link.Title)}\"");
        if (!string.IsNullOrWhiteSpace(link.ImagePath)) attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(link.ImagePath)}\"");

        var sb = new StringBuilder();
        sb.AppendLine($":::link{{{string.Join(' ', attrs)}}}");
        if (!string.IsNullOrWhiteSpace(link.Text))
            sb.AppendLine(link.Text);
        sb.Append(":::");
        return sb.ToString();
    }

    public static string ProjectQuestionToMarkdown(Question question, string fence = ":::") =>
        ContentSpecRegistry.Default.TryGetByQuestionType(question.Type, out var module)
            ? module.ProjectQuestionMarkdown(question, fence, ProjectQuestionToMarkdown)
            : string.Empty;

    private static void AppendLayoutFrontmatter(StringBuilder sb, IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is not { Count: > 0 }) return;
        sb.AppendLine("layoutOverrides:");
        foreach (var kv in overrides)
            sb.AppendLine($"  {kv.Key}: {SpecModuleHelpers.YamlQuote(kv.Value)}");
    }
}
