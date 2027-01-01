namespace Meloberry.Infrastructure.WebApp.Contracts;

internal sealed record ArticlePreviewSidecarModel(
    string Id,
    string? RefKey,
    int Index,
    string Title,
    string Excerpt);

internal sealed record SessionPreviewSidecarModel(
    string SessionId,
    string Title,
    string Description,
    List<ArticlePreviewSidecarModel> Articles);
