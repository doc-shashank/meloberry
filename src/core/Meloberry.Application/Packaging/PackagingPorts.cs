using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Packaging;

public sealed record ImportedWorkspaceInfo(
    string Id,
    string Kind,
    string SubType,
    string StorageDirectory,
    int ItemCount);

public sealed record PackageImportResult(
    ImportedWorkspaceInfo Workspace,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    IReadOnlyDictionary<string, LayoutProfile>? ImportedLayouts = null);

public interface IPackageWorkspaceStore
{
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task CreateQuizAsync(Quiz quiz, CancellationToken cancellationToken = default);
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
