using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Packaging;

public sealed record PackageImportResult(
    WorkspaceListItem Workspace,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    IReadOnlyDictionary<string, LayoutProfile>? ImportedLayouts = null);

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
