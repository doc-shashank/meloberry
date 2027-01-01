namespace Meloberry.Infrastructure.WebApp.Contracts;

internal sealed record ArticleBlockRenderModel(
    string Id,
    string Kind,
    string? TextHtml = null,
    string? ImagePath = null,
    string? CaptionHtml = null,
    string? Alt = null,
    string? Tone = null,
    string? Title = null,
    string? TitleHtml = null,
    SourceCitationRenderModel? SourceCitation = null,
    object? SpecData = null);
