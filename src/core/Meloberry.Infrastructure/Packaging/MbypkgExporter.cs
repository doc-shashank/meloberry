using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Packaging;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Packaging;

public sealed class MbypkgExporter(
    IPackageWorkspaceStore workspaceStore,
    ILayoutRepository layoutRepository,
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
        CancellationToken cancellationToken = default) =>
        MbypkgWriter.WritePackageAsync(
            session.Id,
            "session",
            storageDirectory,
            MbypkgWriter.MapSessionToDto(session, includeLayouts),
            layouts,
            WorkspaceAssetCollector.CollectSessionAssets(session),
            outputPath,
            targetPlatform,
            includeLayouts,
            transactionManager,
            workingDirectoryProvider,
            cancellationToken);

    public Task<Result<string>> ExportQuizAsync(
        Quiz quiz,
        string storageDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform = "desktop",
        bool includeLayouts = false,
        CancellationToken cancellationToken = default) =>
        MbypkgWriter.WritePackageAsync(
            quiz.Id,
            "quiz",
            storageDirectory,
            MbypkgWriter.MapQuizToDto(quiz, includeLayouts),
            layouts,
            WorkspaceAssetCollector.CollectQuizAssets(quiz),
            outputPath,
            targetPlatform,
            includeLayouts,
            transactionManager,
            workingDirectoryProvider,
            cancellationToken);

    public Task<Result<PackageImportResult>> ImportPackageAsync(
        string packagePath,
        string destinationDirectory,
        bool applyGlobalLayouts = true,
        CancellationToken cancellationToken = default) =>
        MbypkgReader.ImportPackageAsync(
            packagePath,
            destinationDirectory,
            applyGlobalLayouts,
            workspaceStore,
            layoutRepository,
            transactionManager,
            cancellationToken);
}
