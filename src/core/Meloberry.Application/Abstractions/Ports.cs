using Meloberry.Domain.Analysis;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Presets;
using Meloberry.Domain.Questions;
using Meloberry.Domain.Quizzes;
using Meloberry.Domain.Sessions;

namespace Meloberry.Application.Abstractions;

public sealed record CopiedAssetResult(string RelativeAssetPath, bool AlreadyExisted);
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

public sealed record SessionLookupContext(StudySession Session, string StorageDirectory);
public sealed record ComponentLookupContext(StudySession Session, SessionComponent Component, string StorageDirectory);
public sealed record ArticleBlockLookupContext(StudySession Session, SessionComponent Component, ArticleBlock Block, string StorageDirectory);
public sealed record QuizOwnerContext(StudySession? Session, SessionComponent? Component, Quiz Quiz, string StorageDirectory);
public sealed record QuestionOwnerContext(StudySession? Session, SessionComponent? Component, Quiz Quiz, Question Question, string StorageDirectory);

public sealed record WorkspaceListItem(string Id, string Kind, string SubType, string StorageDirectory, int ItemCount);
public sealed record PackageImportResult(
    WorkspaceListItem Workspace,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    IReadOnlyDictionary<string, LayoutProfile>? ImportedLayouts = null);

public static class PathConfinement
{
    public static bool TryResolveInside(string rootDirectory, string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains('\0'))
            return false;

        var trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) || EscapesRootBySegments(trimmed))
            return false;

        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var normalizedRel = trimmed.Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(rootFull, normalizedRel)));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(candidate, rootFull, comparison) || !candidate.StartsWith(rootPrefix, comparison))
                return false;

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveInsideAllowingAbsolute(string rootDirectory, string? path, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            return false;

        var trimmed = path.Trim();
        if (!Path.IsPathRooted(trimmed))
            return TryResolveInside(rootDirectory, trimmed, out fullPath);

        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(candidate, rootFull, comparison) || !candidate.StartsWith(rootPrefix, comparison))
                return false;

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveConfinedInputFile(
        string rawPath,
        string componentBaseDir,
        string? specRootDir,
        string? cwdDir,
        out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;

        if (TryResolveInside(componentBaseDir, rawPath, out var compCandidate))
            resolvedPath = compCandidate;
        else if (!string.IsNullOrWhiteSpace(specRootDir) && TryResolveRelativeInsideRoot(componentBaseDir, rawPath, specRootDir, out var nestedCandidate))
            resolvedPath = nestedCandidate;
        else if (!string.IsNullOrWhiteSpace(specRootDir) && TryResolveInside(specRootDir, rawPath, out var rootCandidate))
            resolvedPath = rootCandidate;
        else
            return false;

        if (!File.Exists(resolvedPath) && !StartsWithParentTraversal(rawPath))
        {
            if (!string.IsNullOrWhiteSpace(specRootDir) && TryResolveInside(specRootDir, rawPath, out var rootFallback) && File.Exists(rootFallback))
                resolvedPath = rootFallback;
            else if (!string.IsNullOrWhiteSpace(cwdDir) && TryResolveInside(cwdDir, rawPath, out var cwdFallback) && File.Exists(cwdFallback))
                resolvedPath = cwdFallback;
        }

        return true;
    }

    private static bool TryResolveRelativeInsideRoot(string baseDir, string rawPath, string rootDir, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0')) return false;
        var trimmed = rawPath.Trim();
        if (Path.IsPathRooted(trimmed)) return false;
        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir.Trim()));
            var baseFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            // Compute starting depth of baseFull relative to rootFull so ".." never clamps at a drive root
            int baseDepth = 0;
            if (!string.Equals(baseFull, rootFull, comparison))
            {
                if (!baseFull.StartsWith(rootPrefix, comparison))
                    return false;
                var relBase = baseFull[rootPrefix.Length..];
                baseDepth = relBase.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Length;
            }
            if (EscapesRootBySegments(trimmed, baseDepth))
                return false;

            var candidateFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(baseFull, trimmed.Replace('/', Path.DirectorySeparatorChar))));
            if (!string.Equals(candidateFull, rootFull, comparison) && candidateFull.StartsWith(rootPrefix, comparison))
            {
                resolvedPath = candidateFull;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool EscapesRootBySegments(string relativePath, int initialDepth = 0)
    {
        int depth = initialDepth;
        foreach (var seg in relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".")
                continue;
            if (seg == "..")
            {
                depth--;
                if (depth < 0)
                    return true;
            }
            else
            {
                depth++;
            }
        }
        return false;
    }

    private static bool StartsWithParentTraversal(string rawPath)
    {
        var normalized = rawPath.Trim().Replace('/', '\\');
        return normalized.Equals("..", StringComparison.Ordinal) ||
               normalized.StartsWith("..\\", StringComparison.Ordinal);
    }
}

public interface IWorkingDirectoryProvider
{
    string GetCurrentDirectory();
    string NormalizeDirectoryPath(string? explicitPath);
    bool DirectoryExists(string path);
    bool FileExists(string path);
}

public interface IMutableWorkingDirectoryProvider : IWorkingDirectoryProvider
{
    string ActiveDirectory { get; }
    Result<string> SetActiveDirectory(string directoryPath);
}

public interface IIdGenerator
{
    string NewSessionId();
    string NewComponentId();
    string NewArticleBlockId();
    string NewQuizId();
    string NewQuestionId();
}

public interface IContentInspector
{
    Task<Result<string>> CopyAndVerifyImageAsync(
        string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default);

    async Task<Result<CopiedAssetResult>> CopyAndVerifyImageWithStatusAsync(
        string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default)
    {
        var res = await CopyAndVerifyImageAsync(sourceImagePath, workspaceStorageDirectory, cancellationToken);
        return res.IsSuccess ? new CopiedAssetResult(res.Value, false) : res.Error!;
    }

    Task<Result<CopiedAssetResult>> CopyAndVerifyMarkdownNoteWithStatusAsync(
        string sourceMarkdownPath, string workspaceStorageDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<CopiedAssetResult>.Failure(
            new Error("Asset.MarkdownNotSupported", "Markdown note staging is not supported by this content inspector.", ErrorType.Failure)));

    Task<Result> VerifyStoredAssetAsync(
        string workspaceStorageDirectory, string relativeAssetPath, CancellationToken cancellationToken = default);
}

public interface IWorkspaceRepository
{
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task CreateQuizAsync(Quiz quiz, CancellationToken cancellationToken = default);
    Task SaveQuizAsync(Quiz quiz, CancellationToken cancellationToken = default);
    Task DeleteQuizAsync(string quizId, CancellationToken cancellationToken = default);
    Task<SessionLookupContext?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> FindEntityWorkspaceIdsAsync(string entityId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
    Task<ComponentLookupContext?> FindComponentAsync(string componentId, CancellationToken cancellationToken = default);
    Task<ArticleBlockLookupContext?> FindArticleBlockAsync(string artCompId, CancellationToken cancellationToken = default);
    Task<QuizOwnerContext?> FindQuizContainerAsync(string quizOrComponentId, CancellationToken cancellationToken = default);
    Task<QuestionOwnerContext?> FindQuestionOwnerAsync(string questionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(string? directoryFilter = null, bool includeAll = false, CancellationToken cancellationToken = default);

    Task UpdateSessionMetadataAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateQuizMetadataAsync(Quiz quiz, CancellationToken cancellationToken = default) =>
        SaveQuizAsync(quiz, cancellationToken);

    Task UpdateArticleBlockAsync(StudySession session, ArticleBlock block, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateQuestionAsync(QuizOwnerContext owner, Question question, CancellationToken cancellationToken = default);

    Task UpdateComponentAsync(StudySession session, SessionComponent component, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);
}

public interface ILayoutRepository
{
    Task<IReadOnlyDictionary<string, LayoutProfile>> GetAllProfilesAsync(CancellationToken cancellationToken = default);
    Task SaveProfilesAsync(IReadOnlyCollection<LayoutProfile> profiles, CancellationToken cancellationToken = default);
}

public interface IPackageExporter
{
    Task<Result<string>> ExportSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath, string targetPlatform = "desktop", bool includeLayouts = false, CancellationToken cancellationToken = default);

    Task<Result<string>> ExportQuizAsync(
        Quiz quiz, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath, string targetPlatform = "desktop", bool includeLayouts = false, CancellationToken cancellationToken = default);

    Task<Result<PackageImportResult>> ImportPackageAsync(
        string packagePath, string destinationDirectory, bool applyGlobalLayouts = true, CancellationToken cancellationToken = default);
}

public interface IWebAppGenerator
{
    Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default);

    Task<Result<string>> GenerateForQuizAsync(
        Quiz quiz, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default);
}

public sealed record BuildSignalRequest(
    string WorkspaceId,
    string StorageDirectory,
    string WebOutputDirectory,
    string Title,
    string? SignalDirectory = null,
    string? Source = null);

public sealed record DraftSignalRequest(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId = null,
    string? TargetSpecId = null,
    string? Source = null,
    string? SignalDirectory = null,
    IReadOnlyList<string>? ChangedIds = null);

public sealed record AssetsSignalRequest(
    string WorkspacePath,
    IReadOnlyList<string> ChangedRelativePaths,
    string? Source = null,
    string? SignalDirectory = null);

public interface IBuildSignalWriter
{
    Task<string> WriteWebAppBuiltSignalAsync(BuildSignalRequest request, CancellationToken cancellationToken = default);

    Task<string> WriteDraftUpdatedSignalAsync(DraftSignalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);

    Task<string> WriteAssetsUpdatedSignalAsync(AssetsSignalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);
}

public interface IWorkspaceAgentBridgeWriter
{
    string? ResolveCliExecutablePath();
}

public sealed record DraftSpecValidationIssue(
    string ComponentId,
    string SpecId,
    string ErrorCode,
    string Message,
    string? Hint = null);

public sealed record DraftValidationErrorData(
    int IssueCount,
    IReadOnlyList<DraftSpecValidationIssue> Issues);

public interface IDraftContentValidator
{
    Task<IReadOnlyList<DraftSpecValidationIssue>> ValidateDraftAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        CancellationToken cancellationToken = default);
}

public interface IDraftRepository
{
    Task<WorkspaceDraft> LoadOrCreateDefaultAsync(string workspaceDirectory, CancellationToken cancellationToken = default);
    Task SaveAsync(string workspaceDirectory, WorkspaceDraft draft, CancellationToken cancellationToken = default);
}

public interface IPresetRepository
{
    string PresetsDirectory { get; }
    Task<IReadOnlyList<WorkflowPreset>> ListCustomPresetsAsync(CancellationToken cancellationToken = default);
    Task<WorkflowPreset?> FindCustomByIdAsync(string presetId, CancellationToken cancellationToken = default);
    Task<WorkflowPreset> SaveCustomPresetAsync(WorkflowPreset preset, string? explicitTargetFilePath = null, CancellationToken cancellationToken = default);
    Task<bool> DeleteCustomPresetAsync(string presetId, CancellationToken cancellationToken = default);
    Task WritePresetFileAsync(string filePath, MbyPresetFile presetFile, CancellationToken cancellationToken = default);
    Task<Result<MbyPresetFile>> ReadPresetFileAsync(string filePath, CancellationToken cancellationToken = default);
}

public sealed record DiscoveredWebAppDto(
    string Path,
    string Name,
    int ReportCount,
    string? LatestCompletedAtUtc);

public sealed record DiscoveredWorkspacePdfDto(
    string FileName,
    string FullPath,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteTimeUtc);

public interface IWorkspacePdfDiscoveryService
{
    Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> DiscoverPdfsAsync(
        string? directory,
        CancellationToken cancellationToken = default);
}

public sealed record SavedAnalysisFiles(string JsonPath, string MarkdownPath, SessionAnalysisReport Report);

public sealed record WebAppVerificationReport(
    bool Passed,
    string WebDir,
    string Engine,
    int SlidesChecked,
    int ImagesChecked,
    IReadOnlyList<string> ConsoleErrors,
    IReadOnlyList<string> BrokenAssets,
    IReadOnlyList<string> OverflowIssues,
    IReadOnlyList<string> KatexErrors,
    string? ReportPath,
    IReadOnlyList<string>? OverlayScreenshots = null);

public interface IHeadlessWebAppVerifier
{
    Task<Result<WebAppVerificationReport>> VerifyAsync(
        string webDirectory,
        bool staticOnly = false,
        int timeoutSeconds = 30,
        CancellationToken cancellationToken = default);
}

public interface IAnalysisReportStore
{
    Task<Result<IReadOnlyList<SessionAnalysisReport>>> LoadReportsAsync(string webAppOrReportPath, CancellationToken cancellationToken = default);
    Task<Result<SavedAnalysisFiles>> SaveReportToWebAppDirectoryAsync(string webAppDirectory, string rawReportJson, string? rawMarkdown = null, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(string directory, CancellationToken cancellationToken = default);
}

public static class EngineCapabilities
{
    public static readonly IReadOnlyList<string> All =
    [
        "get.view.spec",
        "get.path.dir",
        "patch.component.links",
        "patch.case.declarative",
        "spec.icons",
        "spec.nested",
        "pkg.import.metadata",
        "batch.atomic",
        "spec.linkTopic",
        "spec.modeGroups",
        "spec.markdownTemplates",
        "reorg.crossComponentMove",
        "reorg.positionalInsert",
        "reorg.clone",
        "reorg.batchReorder",
        "asset.cli",
        "scaffold.cli",
        "preset.mbypreset",
        "markdown.roundTrip",
        "prime.agentsMd",
        "build.allThemes",
        "build.signal",
        "ls.web",
        "analyze.ingest",
        "draft",
        "preset",
        "prime.prompt",
        "check.readiness",
        "asset.markdown",
        "signal.draftUpdated",
        "draft.batch",
        "draft.sync"
    ];
}

public sealed record HostMetadata(
    string ProductName,
    string ExecutableName,
    string Version,
    string Runtime,
    string AppName = "Meloberry",
    string RepositoryUrl = "https://github.com/doc-shashank/meloberry-cli/",
    IReadOnlyList<string>? Capabilities = null);

public interface IHostMetadataProvider { HostMetadata GetMetadata(); }
public enum LayoutEditorTransportMode { Http, HostBridge }

public interface ILayoutEditorPageBuilder
{
    string BuildHtml(
        string initialComponent,
        HostMetadata toolMetadata,
        string? csrfToken = null,
        LayoutEditorTransportMode transportMode = LayoutEditorTransportMode.Http,
        string? appTheme = null);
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
public interface ISpecIconProvider { IReadOnlyDictionary<string, string> GetIcons(IEnumerable<string>? topics = null); }

public interface IStoragePathProvider
{
    string AppDataDirectory { get; }
}

public interface ISignalPolicy
{
    bool IsAutoSignalEnabled { get; }
    string? DefaultSignalDirectory { get; }
}

public sealed class DefaultSignalPolicy(bool isAutoSignalEnabled = false, string? defaultSignalDirectory = null) : ISignalPolicy
{
    public bool IsAutoSignalEnabled { get; } = isAutoSignalEnabled;
    public string? DefaultSignalDirectory { get; } = defaultSignalDirectory;
}

public interface IChainTransactionScope : IDisposable
{
    void Commit();
    void Rollback();
}

public interface IChainTransactionManager
{
    IChainTransactionScope Begin();
    void NotifyWorkspaceMutating(string storageDirectory) { }
    void NotifyDirectoryMutating(string directory) { }
    void BackupFileForRollback(string filePath) { }
}
