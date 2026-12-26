using System.Text.Json;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.WebApp;

public sealed record SlideOriginMetadata(string SourceWorkspaceId, string SourceQuestionId, string? SourceRefKey = null);

public sealed record WebAppPreviewTarget(
    string RootDirectory,
    string DefaultEntryFile,
    string DisplayRoot,
    string ServeTarget,
    bool IsSingleFile)
{
    public static Result<WebAppPreviewTarget> Resolve(string targetPath)
    {
        var fullInput = Path.GetFullPath(targetPath);
        bool isSingleFile = File.Exists(fullInput) &&
            (fullInput.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
             fullInput.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

        if (isSingleFile)
        {
            var rootDir = Path.GetDirectoryName(fullInput)!;
            var entryFile = Path.GetFileName(fullInput);
            return new WebAppPreviewTarget(rootDir, entryFile, fullInput, fullInput, IsSingleFile: true);
        }

        if (!Directory.Exists(fullInput) || !File.Exists(Path.Combine(fullInput, "index.html")))
        {
            return new Error(
                "Analytics.TargetNotFound",
                $"WebApp directory '{targetPath}' does not exist or is missing index.html.",
                ErrorType.NotFound);
        }

        return new WebAppPreviewTarget(fullInput, "index.html", fullInput, fullInput, IsSingleFile: false);
    }
}

public interface IWebAppGenerator
{
    Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = true, string? themeOverride = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null,
        bool singleFile = false,
        string sessionMode = "standard");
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
    string? ResolveAppAssetUrl(string relativePath) => null;
}

public enum CanvasContentMode { None, Data, BodyFile }

public sealed record CanvasSpecContentModel(
    CanvasContentMode Mode = CanvasContentMode.None,
    JsonElement? Data = null,
    string? BodyFile = null);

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
    Task<string> BuildHtmlAsync(
        CanvasDraftModel draft,
        string workspaceDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null,
        IAssetUrlResolver? assetUrlResolver = null,
        CancellationToken cancellationToken = default);
}
