using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.ContentSpecs;

public sealed class SpecLintContext(
    List<LintIssue> issues,
    Func<string?, string, CancellationToken, Task> checkImageAssetAsync,
    Func<Question, CancellationToken, Task> lintNestedQuestionAsync)
{
    public List<LintIssue> Issues { get; } = issues;

    public void AddError(string code, string targetId, string message) =>
        Issues.Add(new LintIssue("Error", code, targetId, message));

    public void AddWarning(string code, string targetId, string message) =>
        Issues.Add(new LintIssue("Warning", code, targetId, message));

    public Task CheckImageAssetAsync(string? relativeAssetPath, string targetId, CancellationToken ct) =>
        checkImageAssetAsync(relativeAssetPath, targetId, ct);

    public Task LintNestedQuestionAsync(Question subQuestion, CancellationToken ct) =>
        lintNestedQuestionAsync(subQuestion, ct);
}

public interface IContentSpecModule
{
    IContentSpecDescriptor Descriptor { get; }
    string Topic => Descriptor.Topic;
    string Category => Descriptor.Category;
    string DisplayName => Descriptor.DisplayName;
    ArticleBlockKind? BlockKind => Descriptor.BlockKind;
    QuestionType? QuestionType => Descriptor.QuestionType;

    bool SupportsImage => false;
    IReadOnlyList<SchemaModeGroupSpec> ModeGroups => [];
    string MarkdownHint { get; }
    string MarkdownStarter { get; }

    SchemaTopicDefinition BuildSchemaDefinition();

    Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct) =>
        Task.CompletedTask;

    Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct) =>
        Task.CompletedTask;

    JsonObject ProjectBlockSpec(ArticleBlock block) =>
        throw new NotSupportedException($"Spec '{Topic}' does not support article block projection.");

    void ProjectQuestionSpec(Question question, JsonObject target, Func<Question, bool, JsonObject> projectNestedQuestion) =>
        throw new NotSupportedException($"Spec '{Topic}' does not support question projection.");

    string ProjectBlockMarkdown(ArticleBlock block) =>
        throw new NotSupportedException($"Spec '{Topic}' does not support article block Markdown projection.");

    string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion) =>
        throw new NotSupportedException($"Spec '{Topic}' does not support question Markdown projection.");
}

public interface IContentSpecRegistry
{
    IReadOnlyList<IContentSpecModule> All { get; }
    bool TryGetByTopic(string? topic, out IContentSpecModule module);
    bool TryGetByBlockKind(ArticleBlockKind kind, out IContentSpecModule module);
    bool TryGetByQuestionType(QuestionType type, out IContentSpecModule module);
}
