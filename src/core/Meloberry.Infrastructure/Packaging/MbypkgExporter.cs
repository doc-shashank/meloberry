using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Packaging;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Packaging;

public sealed class MbypkgExporter(
    IPackageWorkspaceStore workspaceStore,
    ILayoutRepository layoutRepository,
    IIdGenerator idGenerator,
    ChainTransactionManager? transactionManager = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null) : IPackageExporter
{
    public Task<Result<string>> ExportSessionAsync(
        StudySession session,
        string storageDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform = "desktop",
        bool includeLayouts = false,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null) =>
        MbypkgWriter.WriteSingleSessionPackageAsync(
            session,
            storageDirectory,
            layouts,
            outputPath,
            targetPlatform,
            includeLayouts,
            transactionManager,
            workingDirectoryProvider,
            cancellationToken,
            questionOrigins);

    public Task<Result<string>> ExportCourseAsync(
        string courseId,
        string title,
        string? description,
        IReadOnlyList<CoursePackSessionSource> sessions,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform = "desktop",
        bool includeLayouts = false,
        CancellationToken cancellationToken = default) =>
        MbypkgWriter.WriteCoursePackAsync(
            courseId,
            title,
            description,
            sessions,
            layouts,
            outputPath,
            targetPlatform,
            includeLayouts,
            transactionManager,
            workingDirectoryProvider,
            cancellationToken);

    public Task<Result<PackageInspectionResult>> InspectPackageAsync(
        string packagePath,
        bool includeCoverThumbnail = false,
        bool checkConflicts = false,
        string? destinationDirectory = null,
        CancellationToken cancellationToken = default) =>
        MbypkgReader.InspectPackageAsync(
            packagePath,
            includeCoverThumbnail,
            checkConflicts,
            destinationDirectory,
            workspaceStore,
            cancellationToken);

    public Task<Result<UnpackedPackageResult>> UnpackPackageAsync(
        string packagePath,
        string targetDirectory,
        CancellationToken cancellationToken = default,
        bool rejectCoursePack = false) =>
        MbypkgReader.UnpackPackageAsync(packagePath, targetDirectory, cancellationToken, rejectCoursePack);

    public Task<Result<PackageImportResult>> ImportPackageAsync(
        string packagePath,
        string destinationDirectory,
        bool applyGlobalLayouts = true,
        PackageConflictPolicy conflictPolicy = PackageConflictPolicy.Fail,
        CancellationToken cancellationToken = default) =>
        MbypkgReader.ImportPackageAsync(
            packagePath,
            destinationDirectory,
            applyGlobalLayouts,
            conflictPolicy,
            workspaceStore,
            layoutRepository,
            idGenerator,
            transactionManager,
            cancellationToken);

    public static string? ComputeCanonicalManifestDigest(string rawManifestJson) =>
        MbypkgWriter.TryComputeManifestMetadataSha256FromJson(rawManifestJson);
}
