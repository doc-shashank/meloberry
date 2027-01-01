using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed class SpecPayloadMaterializationContext(
    string questionId,
    string containerId,
    JsonQuestionSpec spec,
    string componentAssetDirectory,
    string? specRootDirectory,
    ISidecarFileReader sidecarFileReader,
    Func<string?, CancellationToken, Task<Result<string?>>> resolveImageAsync)
{
    public string QuestionId { get; } = questionId;
    public string ContainerId { get; } = containerId;
    public JsonQuestionSpec Spec { get; } = spec;
    public string ComponentAssetDirectory { get; } = componentAssetDirectory;
    public string? SpecRootDirectory { get; } = specRootDirectory;
    public ISidecarFileReader SidecarFileReader { get; } = sidecarFileReader;

    public Task<Result<string?>> ResolveImageAsync(string? rawImagePath, CancellationToken ct) =>
        resolveImageAsync(rawImagePath, ct);
}

public sealed class SpecInMemoryPayloadContext(
    string componentId,
    string specId,
    string payloadJson,
    string? fallbackImagePath,
    string workspaceDirectory,
    ISidecarFileReader sidecarFileReader,
    List<SpecMaterializationIssue> issues)
{
    public string ComponentId { get; } = componentId;
    public string SpecId { get; } = specId;
    public string PayloadJson { get; } = payloadJson;
    public string? FallbackImagePath { get; } = fallbackImagePath;
    public string WorkspaceDirectory { get; } = workspaceDirectory;
    public ISidecarFileReader SidecarFileReader { get; } = sidecarFileReader;
    public List<SpecMaterializationIssue> Issues { get; } = issues;
}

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
    bool AllowsTopLevelQuestionImagePath => false;
    IReadOnlyList<SchemaModeGroupSpec> ModeGroups => [];
    IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes => EmptyNestedTypes;
    string AuthoringHint { get; }

    SchemaTopicDefinition BuildSchemaDefinition();

    Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct) =>
        Task.CompletedTask;

    Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct) =>
        Task.CompletedTask;

    Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct) =>
        Task.FromResult(Result<string?>.Success(context.Spec.PayloadJson ?? "{}"));

    Task<string?> ResolveInMemoryQuestionPayloadAsync(SpecInMemoryPayloadContext context, CancellationToken ct) =>
        Task.FromResult<string?>(context.PayloadJson);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> EmptyNestedTypes =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal);
}

public interface IContentSpecRegistry
{
    IReadOnlyList<IContentSpecModule> All { get; }
    bool TryGetByTopic(string? topic, out IContentSpecModule module);
    bool TryGetByBlockKind(ArticleBlockKind kind, out IContentSpecModule module);
    bool TryGetByQuestionType(QuestionType type, out IContentSpecModule module);
}
