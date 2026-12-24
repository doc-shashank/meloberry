using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Orchestration;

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
        var unpackDir = Path.Combine(tempRoot, "unpacked");
        var webDir = Path.Combine(tempRoot, "web");
        Directory.CreateDirectory(unpackDir);
        Directory.CreateDirectory(webDir);

        bool ownershipTransferred = false;
        ILocalWebServerHandle? startedHandle = null;

        try
        {
            var unpackRes = await packageExporter.UnpackPackageAsync(packagePath, unpackDir, cancellationToken);
            if (!unpackRes.IsSuccess)
                return unpackRes.Error!;

            var unpacked = unpackRes.Value;
            var baseLayouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
            var layouts = MergeEphemeralImportedLayouts(baseLayouts, unpacked.ImportedLayouts);

            var title = string.IsNullOrWhiteSpace(unpacked.Session.Name)
                ? Path.GetFileNameWithoutExtension(packagePath)
                : unpacked.Session.Name;

            var webRes = await webAppGenerator.GenerateForSessionAsync(
                unpacked.Session,
                unpacked.StorageDirectory,
                layouts,
                webDir,
                includeAllThemes: true,
                themeOverride: null,
                cancellationToken: cancellationToken);

            // Static HTML and copied assets in webDir are self-contained; discard unpacked archive files.
            TemporaryWorkspaceCleanup.TryDeleteDirectory(unpackDir);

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
        return merged;
    }

    private static OpenViewerTargetResponse ToResponse(ViewerSessionInfo info) =>
        new(info.Url, info.Title, info.TargetKind, info.SourcePath, info.ServedRootPath, info.IsEphemeral);
}
