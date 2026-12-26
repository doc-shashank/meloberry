using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Packaging;

public enum PackageConflictPolicy
{
    Fail = 0,
    Copy = 1,
    Overwrite = 2
}

public sealed record PackagePreviewMetadata(
    string Title,
    string Description,
    int SessionCount,
    int ArticleCount,
    int QuestionCount,
    int AssetCount,
    long TotalContentBytes,
    string? CoverImagePath = null);

public sealed record PackageSessionEntryInfo(
    string Id,
    string Title,
    string Description,
    string EntryPath,
    string AssetPrefix,
    int ArticleCount = 0,
    int QuestionCount = 0);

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
    IReadOnlyDictionary<string, LayoutProfile>? ImportedLayouts = null,
    string Kind = "session",
    string PackageId = "",
    IReadOnlyList<ImportedWorkspaceInfo>? Sessions = null,
    IReadOnlyDictionary<string, string>? IdRemap = null);

public sealed record PackageInspectionResult(
    string PackageVersion,
    string Kind,
    string Id,
    string ExportedAtUtc,
    string TargetPlatform,
    int AssetCount,
    bool IncludedLayout,
    IReadOnlyList<string> Assets,
    PackagePreviewMetadata Preview,
    IReadOnlyList<PackageSessionEntryInfo> Sessions,
    bool IntegrityVerified,
    string IntegrityStatus,
    string? IntegrityError = null,
    string? CoverThumbnailDataUri = null,
    IReadOnlyList<string>? ConflictingSessionIds = null);

public sealed record QuestionOriginMetadata(
    string SourceWorkspaceId,
    string SourceQuestionId,
    string? SourceRefKey = null);

public sealed record CoursePackSessionSource(
    StudySession Session,
    string StorageDirectory);

public sealed record UnpackedSessionEntry(
    StudySession Session,
    string StorageDirectory,
    int ExtractedAssetCount);

public sealed record UnpackedPackageResult(
    StudySession Session,
    string StorageDirectory,
    string TargetPlatform,
    bool IncludedLayout,
    IReadOnlyDictionary<string, LayoutProfile>? ImportedLayouts,
    int ExtractedAssetCount,
    string Kind = "session",
    string PackageId = "",
    IReadOnlyList<UnpackedSessionEntry>? Sessions = null);

public interface IPackageWorkspaceStore
{
    Task<bool> SessionExistsAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<string?> GetSessionStorageDirectoryAsync(string sessionId, CancellationToken cancellationToken = default);
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}

public interface IPackageExporter
{
    Task<Result<string>> ExportSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath, string targetPlatform = "desktop", bool includeLayouts = false, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null);

    Task<Result<string>> ExportCourseAsync(
        string courseId,
        string title,
        string? description,
        IReadOnlyList<CoursePackSessionSource> sessions,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform = "desktop",
        bool includeLayouts = false,
        CancellationToken cancellationToken = default);

    Task<Result<PackageInspectionResult>> InspectPackageAsync(
        string packagePath,
        bool includeCoverThumbnail = false,
        bool checkConflicts = false,
        string? destinationDirectory = null,
        CancellationToken cancellationToken = default);

    Task<Result<UnpackedPackageResult>> UnpackPackageAsync(
        string packagePath,
        string targetDirectory,
        CancellationToken cancellationToken = default,
        bool rejectCoursePack = false);

    Task<Result<PackageImportResult>> ImportPackageAsync(
        string packagePath,
        string destinationDirectory,
        bool applyGlobalLayouts = true,
        PackageConflictPolicy conflictPolicy = PackageConflictPolicy.Fail,
        CancellationToken cancellationToken = default);
}
