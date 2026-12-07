using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Domain.Common;

namespace Meloberry.Application.UseCases.Packaging;

public sealed record OpenViewerTargetCommand(string TargetPath);

public sealed record OpenViewerTargetResponse(
    Uri Url,
    string Title,
    ViewerTargetKind TargetKind,
    string SourcePath,
    string ServedRootPath,
    bool IsEphemeral);

public sealed class OpenViewerTargetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPackageExporter packageExporter,
    IWorkspaceRepository workspaceRepository,
    ILayoutRepository layoutRepository,
    IWebAppGenerator webAppGenerator,
    ILocalWebHost localWebHost,
    IViewerSessionManager viewerSessionManager)
{
    public async Task<Result<OpenViewerTargetResponse>> HandleAsync(
        OpenViewerTargetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.TargetPath))
            return new Error("Viewer.InvalidTarget", "Target path cannot be empty. Select a WebApp directory or .mbypkg file.", ErrorType.Validation);

        var raw = command.TargetPath.Trim();
        string fullPath;
        try
        {
            fullPath = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), raw));
        }
        catch (Exception ex)
        {
            return new Error("Viewer.InvalidTarget", $"Invalid viewer target path '{command.TargetPath}': {ex.Message}", ErrorType.Validation);
        }

        if (workingDirectoryProvider.DirectoryExists(fullPath))
            return await OpenWebAppDirectoryAsync(fullPath, cancellationToken);

        if (workingDirectoryProvider.FileExists(fullPath))
        {
            var fileName = Path.GetFileName(fullPath);
            if (string.Equals(fileName, "index.html", StringComparison.OrdinalIgnoreCase))
            {
                var parentDir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(parentDir) && workingDirectoryProvider.DirectoryExists(parentDir))
                    return await OpenWebAppDirectoryAsync(parentDir, cancellationToken);
            }

            if (string.Equals(Path.GetExtension(fullPath), ".mbypkg", StringComparison.OrdinalIgnoreCase))
                return await OpenMbypkgAsync(fullPath, cancellationToken);

            return new Error(
                "Viewer.UnsupportedTarget",
                $"Unsupported viewer target '{fileName}'. Select a WebApp folder containing index.html or a .mbypkg package.",
                ErrorType.Validation);
        }

        return new Error("Viewer.TargetNotFound", $"Viewer target '{fullPath}' was not found.", ErrorType.NotFound);
    }

    private async Task<Result<OpenViewerTargetResponse>> OpenWebAppDirectoryAsync(
        string directoryPath,
        CancellationToken cancellationToken)
    {
        var trimmedDir = Path.TrimEndingDirectorySeparator(directoryPath);
        var indexPath = Path.Combine(trimmedDir, "index.html");
        if (!workingDirectoryProvider.FileExists(indexPath))
        {
            return new Error(
                "Viewer.IndexNotFound",
                $"Directory '{trimmedDir}' does not contain an index.html WebApp entry point.",
                ErrorType.Validation);
        }

        var serverRes = await localWebHost.StartWebAppPreviewAsync(trimmedDir, exitAfterFirstAnalysis: false, onAnalysisCaptured: null, cancellationToken);
        if (!serverRes.IsSuccess)
            return serverRes.Error!;

        var title = Path.GetFileName(trimmedDir);
        if (string.IsNullOrWhiteSpace(title)) title = "WebApp";

        var sessionInfo = new ViewerSessionInfo(
            Url: serverRes.Value.BaseUrl,
            Title: title,
            TargetKind: ViewerTargetKind.WebAppDirectory,
            SourcePath: trimmedDir,
            ServedRootPath: trimmedDir,
            IsEphemeral: false);

        await viewerSessionManager.SetActiveAsync(serverRes.Value, sessionInfo, ephemeralTempDirectory: null, cancellationToken);
        return ToResponse(sessionInfo);
    }

    private async Task<Result<OpenViewerTargetResponse>> OpenMbypkgAsync(
        string packagePath,
        CancellationToken cancellationToken)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"mby_viewer_{Guid.NewGuid():N}");
        var importDir = Path.Combine(tempRoot, "import");
        var webDir = Path.Combine(tempRoot, "web");
        Directory.CreateDirectory(importDir);
        Directory.CreateDirectory(webDir);

        bool ownershipTransferred = false;
        string? importedId = null;
        string? importedKind = null;
        ILocalWebServerHandle? startedHandle = null;

        try
        {
            var importRes = await packageExporter.ImportPackageAsync(packagePath, importDir, applyGlobalLayouts: false, cancellationToken: cancellationToken);
            if (!importRes.IsSuccess)
                return importRes.Error!;

            importedId = importRes.Value.Workspace.Id;
            importedKind = importRes.Value.Workspace.Kind;
            var storageDir = importRes.Value.Workspace.StorageDirectory;
            var baseLayouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
            var layouts = MergeEphemeralImportedLayouts(baseLayouts, importRes.Value.ImportedLayouts);

            string title;
            Result<string> webRes;
            if (string.Equals(importedKind, "session", StringComparison.OrdinalIgnoreCase))
            {
                var sessionCtx = await workspaceRepository.FindSessionAsync(importedId, cancellationToken);
                if (sessionCtx is null)
                    return new Error("Viewer.ImportLoadFailed", $"Imported session '{importedId}' could not be loaded.", ErrorType.Failure);

                title = string.IsNullOrWhiteSpace(sessionCtx.Session.Name)
                    ? Path.GetFileNameWithoutExtension(packagePath)
                    : sessionCtx.Session.Name;
                webRes = await webAppGenerator.GenerateForSessionAsync(
                    sessionCtx.Session,
                    storageDir,
                    layouts,
                    webDir,
                    includeAllThemes: true,
                    themeOverride: null,
                    cancellationToken: cancellationToken);
            }
            else if (string.Equals(importedKind, "quiz", StringComparison.OrdinalIgnoreCase))
            {
                var quizCtx = await workspaceRepository.FindQuizContainerAsync(importedId, cancellationToken);
                if (quizCtx is null)
                    return new Error("Viewer.ImportLoadFailed", $"Imported quiz '{importedId}' could not be loaded.", ErrorType.Failure);

                title = string.IsNullOrWhiteSpace(quizCtx.Quiz.Name)
                    ? Path.GetFileNameWithoutExtension(packagePath)
                    : quizCtx.Quiz.Name;
                webRes = await webAppGenerator.GenerateForQuizAsync(
                    quizCtx.Quiz,
                    storageDir,
                    layouts,
                    webDir,
                    includeAllThemes: true,
                    themeOverride: null,
                    cancellationToken: cancellationToken);
            }
            else
            {
                return new Error("Viewer.UnsupportedKind", $"Unsupported package kind '{importedKind}'.", ErrorType.Validation);
            }

            // Immediately unregister the temporary imported workspace; static HTML in webDir is self-contained.
            await TemporaryWorkspaceCleanup.CleanupImportedWorkspaceAsync(
                workspaceRepository,
                string.Equals(importedKind, "session", StringComparison.OrdinalIgnoreCase) ? importedId : null,
                string.Equals(importedKind, "quiz", StringComparison.OrdinalIgnoreCase) ? importedId : null,
                importDir);
            importedId = null;

            if (!webRes.IsSuccess)
                return webRes.Error!;

            var resolvedWebDir = Path.GetDirectoryName(webRes.Value) ?? webDir;
            var serverRes = await localWebHost.StartWebAppPreviewAsync(resolvedWebDir, exitAfterFirstAnalysis: false, onAnalysisCaptured: null, cancellationToken);
            if (!serverRes.IsSuccess)
                return serverRes.Error!;

            startedHandle = serverRes.Value;
            var sessionInfo = new ViewerSessionInfo(
                Url: startedHandle.BaseUrl,
                Title: string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(packagePath) : title,
                TargetKind: ViewerTargetKind.Mbypkg,
                SourcePath: packagePath,
                ServedRootPath: resolvedWebDir,
                IsEphemeral: true);

            await viewerSessionManager.SetActiveAsync(startedHandle, sessionInfo, ephemeralTempDirectory: tempRoot, cancellationToken);
            ownershipTransferred = true;
            return ToResponse(sessionInfo);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(importedId) && !string.IsNullOrWhiteSpace(importedKind))
            {
                await TemporaryWorkspaceCleanup.CleanupImportedWorkspaceAsync(
                    workspaceRepository,
                    string.Equals(importedKind, "session", StringComparison.OrdinalIgnoreCase) ? importedId : null,
                    string.Equals(importedKind, "quiz", StringComparison.OrdinalIgnoreCase) ? importedId : null,
                    tempDirectory: null);
            }

            if (!ownershipTransferred)
            {
                if (startedHandle is not null)
                {
                    try { await startedHandle.DisposeAsync(); }
                    catch { }
                }
                TemporaryWorkspaceCleanup.TryDeleteDirectory(tempRoot);
            }
        }
    }

    private static IReadOnlyDictionary<string, Meloberry.Domain.Layouts.LayoutProfile> MergeEphemeralImportedLayouts(
        IReadOnlyDictionary<string, Meloberry.Domain.Layouts.LayoutProfile> baseLayouts,
        IReadOnlyDictionary<string, Meloberry.Domain.Layouts.LayoutProfile>? importedLayouts)
    {
        if (importedLayouts is not { Count: > 0 })
            return baseLayouts;

        var merged = new Dictionary<string, Meloberry.Domain.Layouts.LayoutProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (target, baseProfile) in baseLayouts)
            merged[target] = Meloberry.Domain.Layouts.LayoutProfile.Rehydrate(target, baseProfile.Values);
        foreach (var (target, importedProfile) in importedLayouts)
            merged[target] = Meloberry.Domain.Layouts.LayoutProfile.Rehydrate(target, importedProfile.Values);

        var baseTheme = Meloberry.Domain.Layouts.LayoutBoundsCatalog.ResolveDeckGlobalValue(baseLayouts, "themeMode", "berry");
        var baseSlideMs = Meloberry.Domain.Layouts.LayoutBoundsCatalog.ResolveDeckGlobalValue(baseLayouts, "slideTransitionMs", "380");
        var resolvedTheme = Meloberry.Domain.Layouts.LayoutBoundsCatalog.ResolveDeckGlobalValue(importedLayouts, "themeMode", baseTheme);
        var resolvedSlideMs = Meloberry.Domain.Layouts.LayoutBoundsCatalog.ResolveDeckGlobalValue(importedLayouts, "slideTransitionMs", baseSlideMs);
        foreach (var target in Meloberry.Domain.Layouts.LayoutBoundsCatalog.AllValidTargets)
        {
            if (merged.TryGetValue(target, out var p))
            {
                p.SetProperty("themeMode", resolvedTheme);
                p.SetProperty("slideTransitionMs", resolvedSlideMs);
            }
        }
        return merged;
    }

    private static OpenViewerTargetResponse ToResponse(ViewerSessionInfo info) =>
        new(info.Url, info.Title, info.TargetKind, info.SourcePath, info.ServedRootPath, info.IsEphemeral);
}

public sealed class CloseViewerTargetHandler(IViewerSessionManager viewerSessionManager)
{
    public async Task<Result<bool>> HandleAsync(CancellationToken cancellationToken = default) =>
        await viewerSessionManager.CloseAsync(cancellationToken);
}
