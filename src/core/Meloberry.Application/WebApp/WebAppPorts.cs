using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.WebApp;

public interface IWebAppGenerator
{
    Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default);

    Task<Result<string>> GenerateForQuizAsync(
        Quiz quiz, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default);
}

public interface IAssetUrlResolver
{
    string? ResolveAssetUrl(string fullFilePath);
}

public interface IDraftCanvasPageBuilder
{
    string BuildHtml(
        WorkspaceDraft draft,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null);

    Task<string> BuildHtmlAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null,
        IAssetUrlResolver? assetUrlResolver = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildHtml(draft, layouts, activeComponentId, activeQuestionSpecId, appTheme));
}
