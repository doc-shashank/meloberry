namespace Meloberry.Infrastructure.WebApp.Contracts;

internal sealed record SourceCitationRenderModel(
    int PageNumber,
    string Label,
    string? DocumentId = null,
    string? SourceTitle = null,
    string? SourcePath = null,
    string? FigureId = null,
    double[]? Region = null);

internal sealed record SlideRenderModel(
    string Id,
    string Kind,
    Dictionary<string, string>? LayoutOverrides = null,
    string? Title = null,
    string? RefKey = null,
    int? ComponentIndex = null,
    string? ComponentId = null,
    string? TopicTitle = null,
    string? SourceWorkspaceId = null,
    string? SourceQuestionId = null,
    string? SourceRefKey = null,
    SourceCitationRenderModel? SourceCitation = null,
    List<ArticleBlockRenderModel>? ArticleBlocks = null,
    List<SlideRenderModel>? Questions = null,
    object? SpecData = null);
