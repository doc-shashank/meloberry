namespace Meloberry.Infrastructure.WebApp.Contracts;

internal sealed record WebBundlePayload(
    string Id,
    string Title,
    string? Description,
    string ThemeMode,
    string SlideTransitionMs,
    Dictionary<string, Dictionary<string, string>> Profiles,
    WebGeneratorInfoModel Generator,
    List<SlideRenderModel> Slides,
    string SessionMode = "standard",
    string? Subject = null,
    string? Topic = null,
    int PayloadVersion = 2,
    Dictionary<string, object?>? Extensions = null);

internal sealed record WebGeneratorInfoModel(
    string ToolName,
    string Executable,
    string Version,
    string Runtime,
    string GeneratedAtUtc,
    string AppName = "Meloberry",
    string RepositoryUrl = "https://github.com/doc-shashank/meloberry");

internal sealed record LinkCardRenderModel(
    string Id,
    string? Title,
    string? TextHtml,
    string? ImagePath);
