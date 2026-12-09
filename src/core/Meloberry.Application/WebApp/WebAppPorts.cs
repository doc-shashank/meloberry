using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.WebApp;

public sealed record SlideOriginMetadata(string SourceWorkspaceId, string SourceQuestionId);

public interface IWebAppGenerator
{
    Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null);

    Task<Result<string>> GenerateForQuizAsync(
        Quiz quiz, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null);
}

public interface IExternalSessionPreviewProvider
{
    Task<StudySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}

public sealed record CapturedAnalysisResult(
    string JsonPath,
    string MarkdownPath,
    string MarkdownReport,
    object Report);

public interface IWebAppAnalysisIngestor
{
    Task<Result<CapturedAnalysisResult>> SaveReportToWebAppDirectoryAsync(
        string webAppDirectory,
        string rawReportJson,
        string? rawMarkdown = null,
        CancellationToken cancellationToken = default);
}

public interface IAssetUrlResolver
{
    string? ResolveAssetUrl(string fullFilePath);
}

public enum CanvasContentMode { None, RawText, MarkdownFile, ImageFile }

public sealed record CanvasSpecContentModel(
    CanvasContentMode Mode = CanvasContentMode.None,
    string? RawText = null,
    string? MarkdownFilePath = null,
    string? ImagePath = null,
    string? Caption = null,
    string? AltText = null);

public sealed record CanvasSpecModel(
    string Id,
    string Topic,
    string? Subtype = null,
    CanvasSpecContentModel? Content = null);

public sealed record CanvasComponentModel(
    string Id,
    bool IsQuiz,
    string? Title,
    IReadOnlyList<CanvasSpecModel> OrderedItems);

public sealed record CanvasDraftModel(
    string? WorkingDirectory,
    IReadOnlyList<CanvasComponentModel> Components);

public interface IDraftCanvasPageBuilder
{
    string BuildHtml(
        CanvasDraftModel draft,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null);

    Task<string> BuildHtmlAsync(
        CanvasDraftModel draft,
        string workspaceDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null,
        IAssetUrlResolver? assetUrlResolver = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildHtml(draft, layouts, activeComponentId, activeQuestionSpecId, appTheme));
}
