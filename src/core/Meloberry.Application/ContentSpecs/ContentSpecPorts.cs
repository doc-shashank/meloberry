using System.Text.Json;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record JsonMcqOptionSpec(int Index, string? Text, string? ImagePath, bool IsCorrect, string? Explanation = null);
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
    SourceCitation? SourceCitation = null,
    int StageIndex = 0,
    bool ShuffleOptions = false);

public sealed record DeclarativeArticleBlockSpec(
    string Kind,
    string? Text,
    string? ImagePath,
    string? Ref = null,
    string? Caption = null,
    string? Alt = null,
    string? Tone = null,
    string? Title = null,
    string? PayloadJson = null,
    SourceCitation? SourceCitation = null,
    int StageIndex = 0);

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
    string? Title,
    string? Description,
    string? QuizType,
    IReadOnlyList<DeclarativeComponentSpec>? Components,
    IReadOnlyList<DeclarativeArticleBlockSpec>? Blocks,
    IReadOnlyList<JsonQuestionSpec>? Questions,
    Dictionary<string, string>? LayoutOverrides,
    string? AssetBaseDirectory = null,
    string? Ref = null,
    IReadOnlyList<DeclarativeLinkCardSpec>? Links = null,
    string? Subject = null,
    string? Topic = null);

public sealed record SessionIrValidationIssue(
    string Path,
    string ErrorCode,
    string Message,
    string? Hint = null,
    string? ComponentId = null,
    string? SpecId = null);

public sealed record SessionIrValidationErrorData(
    int TotalIssues,
    IReadOnlyList<SessionIrValidationIssue> Issues);

public sealed record SessionIrSpecDocument(
    string Id,
    string Topic,
    int InstanceNumber,
    string? Subtype,
    string? BodyFile,
    JsonElement? Data,
    string? Notes);

public sealed record SessionIrComponentDocument(
    string Id,
    string Kind,
    string Title,
    IReadOnlyList<SessionIrSpecDocument> Specs);

public sealed record SessionIrDocument(
    string Title,
    string? Description,
    IReadOnlyList<SessionIrComponentDocument> Components,
    string? Subject = null,
    string? Topic = null);

public sealed record SessionIrLoadResult(
    DeclarativeApplySpec? Spec,
    SessionIrDocument? Document,
    IReadOnlyList<SessionIrValidationIssue> Issues)
{
    public bool IsSuccess => Issues.Count == 0 && Spec is not null;
}

public interface ISessionIrLoader
{
    Task<SessionIrLoadResult> LoadFileAsync(
        string sessionJsonPath,
        string? workspaceDirectory = null,
        CancellationToken cancellationToken = default);

    Task<SessionIrLoadResult> LoadJsonAsync(
        string rawJson,
        string baseDirectory,
        string sourceLabel = "<json>",
        CancellationToken cancellationToken = default);

    Task<Result<DeclarativeApplySpec>> ParseSpecDataAsync(
        string topic,
        JsonElement? data,
        string? bodyFile = null,
        string? baseDirectory = null,
        string? refKey = null,
        Dictionary<string, string>? layoutOverrides = null,
        CancellationToken cancellationToken = default);
}

public interface ISpecIconProvider { IReadOnlyDictionary<string, string> GetIcons(IEnumerable<string>? topics = null); }

public interface ISidecarFileReader
{
    bool FileExists(string fullPath);
    long GetFileLength(string fullPath);
    Task<string> ReadAllTextAsync(string fullPath, CancellationToken cancellationToken = default);
}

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
    Task<IReadOnlyList<PendingSpecItem>> GetPendingSpecsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PendingSpecItem>>([]);
}
