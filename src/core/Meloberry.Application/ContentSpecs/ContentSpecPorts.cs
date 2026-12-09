using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record JsonMcqOptionSpec(int Index, string? Text, string? ImagePath, bool IsCorrect);
public sealed record JsonFlashcardSideSpec(string? Text, string? ImagePath, string? TextPosition);

public sealed record JsonQuestionSpec(
    string Type,
    string? Text,
    int? MaxOptions,
    bool IsMultiCorrect,
    IReadOnlyList<JsonMcqOptionSpec> Options,
    JsonFlashcardSideSpec? Front,
    JsonFlashcardSideSpec? Back,
    Dictionary<string, string>? LayoutOverrides,
    string? ImagePath = null,
    string? Explanation = null,
    string? Ref = null,
    string? PayloadJson = null,
    IReadOnlyList<JsonQuestionSpec>? SubQuestions = null);

public sealed record DeclarativeArticleBlockSpec(
    string Kind,
    string? Text,
    string? ImagePath,
    string? Ref = null,
    string? Caption = null,
    string? Alt = null,
    string? Tone = null,
    string? Title = null,
    string? PayloadJson = null);

public sealed record DeclarativeLinkCardSpec(
    string Id,
    string? Title,
    string? Text,
    string? ImagePath = null);

public sealed record DeclarativeComponentSpec(
    string Kind,
    string? Title,
    string? QuizType,
    IReadOnlyList<DeclarativeArticleBlockSpec>? Blocks,
    IReadOnlyList<JsonQuestionSpec>? Questions,
    Dictionary<string, string>? LayoutOverrides,
    string? Ref = null,
    string? SourceDirectory = null,
    IReadOnlyList<DeclarativeLinkCardSpec>? Links = null);

public sealed record DeclarativeApplySpec(
    string? Kind,
    string? Name,
    string? Description,
    string? Title,
    string? QuizType,
    IReadOnlyList<DeclarativeComponentSpec>? Components,
    IReadOnlyList<DeclarativeArticleBlockSpec>? Blocks,
    IReadOnlyList<JsonQuestionSpec>? Questions,
    Dictionary<string, string>? LayoutOverrides,
    string? AssetBaseDirectory = null,
    string? Ref = null,
    IReadOnlyList<string>? Order = null,
    IReadOnlyList<DeclarativeLinkCardSpec>? Links = null);

public interface IDeclarativeSpecLoader
{
    Task<Result<DeclarativeApplySpec>> LoadAsync(string specPath, CancellationToken cancellationToken = default);
    Task<Result<DeclarativeApplySpec>> LoadFromTextAsync(string rawText, CancellationToken cancellationToken = default);

    Task<Result<DeclarativeApplySpec>> LoadFromMarkdownFilesAsync(
        IReadOnlyDictionary<string, string> markdownFiles,
        string? assetBaseDirectory,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<DeclarativeApplySpec>.Failure(
            new Error("SpecLoader.NotSupported", "In-memory multi-file Markdown loading is not supported by this loader.", ErrorType.Failure)));

    Task<Result<DeclarativeApplySpec>> ParseFragmentAsync(
        string topic,
        string rawFragment,
        string? subtype = null,
        string? imagePath = null,
        string? caption = null,
        string? alt = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<DeclarativeApplySpec>.Failure(
            new Error("SpecLoader.NotSupported", "Single-fragment Markdown parsing is not supported by this loader.", ErrorType.Failure)));
}

public interface ISpecIconProvider { IReadOnlyDictionary<string, string> GetIcons(IEnumerable<string>? topics = null); }

public sealed record ResolvedLintEntity(
    string EntityKind,
    string EntityId,
    string WorkspaceId,
    string StorageDirectory,
    StudySession? Session = null,
    SessionComponent? Component = null,
    ArticleBlock? ArticleBlock = null,
    Quiz? Quiz = null,
    Question? Question = null);

public interface IWorkspaceEntityLintResolver
{
    Task<Result<ResolvedLintEntity>> ResolveEntityAsync(string address, CancellationToken cancellationToken = default);
    Task<StudySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}
