using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Packaging;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ExportCoursePackCommand(
    IReadOnlyList<string> SessionIds,
    string? Title = null,
    string? Description = null,
    string? OutputPath = null,
    string TargetPlatform = "desktop",
    bool IncludeLayout = false,
    bool SkipInvalid = false);

public sealed record ExportCoursePackResponse(
    string CourseId,
    string Title,
    string PackagePath,
    IReadOnlyList<string> SessionIds,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<SkippedSessionItem>? SkippedItems = null);

public sealed class ExportCoursePackHandler(
    ILayoutRepository layoutRepository,
    LintHandler lintHandler,
    IPackageExporter packageExporter,
    IIdGenerator idGenerator)
{
    public async Task<Result<ExportCoursePackResponse>> HandleAsync(
        ExportCoursePackCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var platform = command.TargetPlatform.Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{command.TargetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        if (command.SessionIds is not { Count: >= 1 })
            return new Error("Export.EmptyCourse", "Course pack export requires at least one session ID.", ErrorType.Validation);

        var distinctIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in command.SessionIds)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var trimmed = raw.Trim();
            if (!seen.Add(trimmed))
                return new Error("Package.DuplicateSessionId", $"Duplicate session ID '{trimmed}' cannot be exported multiple times in one course pack.", ErrorType.Validation);
            distinctIds.Add(trimmed);
        }

        if (distinctIds.Count == 0)
            return new Error("Export.EmptyCourse", "Course pack export requires at least one valid session ID.", ErrorType.Validation);

        var sources = new List<CoursePackSessionSource>(distinctIds.Count);
        var allSkipped = new List<SkippedSessionItem>();
        foreach (var sessionId in distinctIds)
        {
            var resolved = await lintHandler.LintAndResolveWorkspaceAsync(
                sessionId,
                "Export.TargetNotFound",
                $"Session '{sessionId}' was not found.",
                cancellationToken,
                skipInvalid: command.SkipInvalid);
            if (!resolved.IsSuccess)
                return resolved.Error!;

            if (resolved.Value.SkippedItems is { Count: > 0 })
                allSkipped.AddRange(resolved.Value.SkippedItems);

            sources.Add(new CoursePackSessionSource(resolved.Value.Session, resolved.Value.StorageDirectory));
        }

        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        List<string>? warnings = null;
        if (!command.IncludeLayout && ExportPackageHandler.HasActiveLayoutOverrides(sources.Select(s => s.Session), layouts))
        {
            warnings = ["Non-default layouts or entity overrides omitted (pass --include-layout to bundle)."];
        }

        var rawSessionId = idGenerator.NewSessionId();
        var courseId = rawSessionId.StartsWith("Session_", StringComparison.Ordinal)
            ? "Course_" + rawSessionId["Session_".Length..]
            : $"Course_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}";

        var resolvedTitle = !string.IsNullOrWhiteSpace(command.Title)
            ? command.Title.Trim()
            : sources.Count == 1
                ? sources[0].Session.Name
                : $"{sources[0].Session.Name} (+{sources.Count - 1} more)";

        var resolvedDescription = !string.IsNullOrWhiteSpace(command.Description)
            ? command.Description.Trim()
            : $"Meloberry Course Pack containing {sources.Count} study session(s).";

        var exportRes = await packageExporter.ExportCourseAsync(
            courseId,
            resolvedTitle,
            resolvedDescription,
            sources,
            layouts,
            command.OutputPath,
            platform,
            command.IncludeLayout,
            cancellationToken);

        return exportRes.IsSuccess
            ? new ExportCoursePackResponse(
                courseId,
                resolvedTitle,
                exportRes.Value,
                sources.Select(s => s.Session.Id).ToList(),
                platform,
                command.IncludeLayout,
                warnings,
                allSkipped.Count > 0 ? allSkipped : null)
            : exportRes.Error!;
    }
}
