using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Infrastructure.Packaging;

internal sealed record PackagePreviewDto(
    string Title,
    string Description,
    int SessionCount,
    int ArticleCount,
    int QuestionCount,
    int AssetCount,
    long TotalContentBytes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CoverImagePath = null);

internal sealed record PackageSessionEntryDto(
    string Id,
    string Title,
    string Description,
    string EntryPath,
    string AssetPrefix,
    int ArticleCount = 0,
    int QuestionCount = 0);

internal sealed record PackageManifest(
    string PackageVersion,
    string Kind,
    string Id,
    string ExportedAtUtc,
    List<string> Assets,
    string TargetPlatform,
    PackagePreviewDto? Preview = null,
    List<PackageSessionEntryDto>? Sessions = null,
    Dictionary<string, string>? Integrity = null);

internal sealed record SessionPackageDto(
    string Id,
    string? ActiveComponentId,
    List<ComponentPackageDto> Components,
    string? Name = null,
    string? Description = null,
    string? Subject = null,
    string? Topic = null);

internal sealed record ComponentPackageDto(
    string Id,
    int Index,
    string Kind,
    QuizPackageDto? Quiz,
    List<ArticleBlockPackageDto> ArticleBlocks,
    Dictionary<string, string>? LayoutOverrides,
    string? Title = null,
    string? RefKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<ArticleLinkCard>? Links = null);

internal sealed record ArticleBlockPackageDto(
    string Id,
    int Index,
    string Kind,
    string? TextContent,
    string? ImagePath,
    string? Caption = null,
    string? Alt = null,
    string? CalloutTone = null,
    string? Title = null,
    string? RefKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PayloadJson = null,
    int StageIndex = 0);

internal sealed record QuizPackageDto(
    string Id,
    string QuizType,
    List<QuestionPackageDto> Questions,
    string? Name = null,
    string? Description = null);

internal sealed record QuestionPackageDto(
    string Id,
    int Index,
    string QuestionType,
    string? PromptText,
    int MaxOptions,
    bool IsMultiCorrect,
    List<OptionPackageDto> Options,
    SidePackageDto? Front,
    SidePackageDto? Back,
    Dictionary<string, string>? LayoutOverrides,
    string? PromptImagePath = null,
    string? Explanation = null,
    string? RefKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PayloadJson = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceWorkspaceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceQuestionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceRefKey = null,
    int StageIndex = 0,
    bool ShuffleOptions = false);

internal sealed record OptionPackageDto(
    int Index,
    string? Text,
    string? ImagePath,
    bool IsCorrect,
    string? Explanation = null);

internal sealed record SidePackageDto(
    string? Text,
    string? ImagePath,
    string Position,
    bool IsPositionExplicit = false);
