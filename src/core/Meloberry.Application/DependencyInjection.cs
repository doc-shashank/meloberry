using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services) =>
        services
            .AddKernel()
            .AddContentSpecsDomain()
            .AddWorkspacesDomain()
            .AddDraftingDomain()
            .AddLayoutsDomain()
            .AddWebAppDomain()
            .AddPackagingDomain()
            .AddPdfDomain()
            .AddMediaDomain()
            .AddAnalyticsDomain()
            .AddVerificationDomain()
            .AddLiveSyncDomain()
            .AddAgentBridgeDomain()
            .AddOrchestration();

    public static IServiceCollection AddKernel(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKernelDiagnostics>(NullKernelDiagnostics.Instance);
        return services;
    }

    public static IServiceCollection AddLiveSyncDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor("build.signal", "signal.draftUpdated"));
        services.TryAddSingleton<IWorkspaceEventBus, InMemoryWorkspaceEventBus>();
        services.TryAddSingleton<ISignalPolicy>(_ => new DefaultSignalPolicy());
        return services;
    }

    public static IServiceCollection AddContentSpecsDomain(this IServiceCollection services)
    {
        DomainContentSpecRegistry.RegisterQuestionKindCatalog();
        services.TryAddSingleton<IQuestionKindCatalog>(_ => DomainContentSpecRegistry.QuestionKindCatalog);
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "spec.icons",
                "spec.nested",
                "spec.linkTopic",
                "spec.modeGroups",
                "spec.jsonTemplates",
                "spec.schema",
                "session.census",
                "lint.check"));
        services.TryAddSingleton<IContentSpecRegistry>(ContentSpecRegistry.Default);
        services.AddScoped<LintHandler>();
        services.AddScoped<GetSchemaHandler>();
        services.AddScoped<GetSessionCensusHandler>();
        return services;
    }

    public static IServiceCollection AddWorkspacesDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "session.list",
                "session.create",
                "session.info",
                "session.rename",
                "session.rm",
                "session.checkout",
                "session.pull"));
        services.AddScoped<ManagedSessionResolver>();
        services.AddScoped<EntityAddressResolver>();
        services.AddScoped<WorkspaceMediaAdapter>();
        services.AddScoped<IWorkspaceDirectoryResolver>(sp => sp.GetRequiredService<WorkspaceMediaAdapter>());
        services.AddScoped<IWorkspaceEntityLintResolver, WorkspaceEntityLintResolver>();
        services.AddScoped<ListWorkspacesHandler>();
        services.AddScoped<WorkspaceApplyHandler>();
        return services;
    }

    public static IServiceCollection AddDraftingDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "draft",
                "draft.batch",
                "preset",
                "preset.mbypreset",
                "check.readiness"));
        services.AddScoped<GenerateScaffoldHandler>();
        services.AddScoped<GetDraftHandler>();
        services.AddScoped<ReplaceDraftHandler>();
        services.AddScoped<MutateDraftHandler>();
        services.AddScoped<BatchDraftMutationsHandler>();
        services.AddScoped<CheckDraftReadinessHandler>();
        services.AddScoped<ListPresetsHandler>();
        services.AddScoped<SavePresetHandler>();
        services.AddScoped<DeletePresetHandler>();
        services.AddScoped<ImportPresetHandler>();
        services.AddScoped<ExportPresetHandler>();
        services.AddScoped<ApplyPresetHandler>();
        return services;
    }

    public static IServiceCollection AddLayoutsDomain(this IServiceCollection services)
    {
        LayoutBoundsCatalog.RegisterEntityOverrideValidator();
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor("layout.get", "layout.set", "layout.reset", "layout.edit"));
        services.AddSingleton<ISchemaTopicContributor, LayoutsSchemaTopicContributor>();
        services.AddScoped<GetLayoutBoundsHandler>();
        services.AddScoped<SetLayoutPropertyHandler>();
        services.AddScoped<SaveLayoutProfilesHandler>();
        services.AddScoped<ResetLayoutProfileHandler>();
        services.AddScoped<GetLayoutEditorHtmlHandler>();
        return services;
    }

    public static IServiceCollection AddWebAppDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor("build.allThemes", "build.singleFile"));
        services.AddSingleton<ISchemaTopicContributor, WebAppSchemaTopicContributor>();
        services.AddScoped<CompileWebAppHandler>();
        services.AddScoped<CloseViewerTargetHandler>();
        return services;
    }

    public static IServiceCollection AddPackagingDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "pkg.export",
                "pkg.exportCourse",
                "pkg.inspect",
                "pkg.import",
                "pkg.openForEdit"));
        services.AddSingleton<ISchemaTopicContributor, PackagingSchemaTopicContributor>();
        services.AddScoped<ExportPackageHandler>();
        services.AddScoped<InspectPackageHandler>();
        services.AddScoped<ImportPackageHandler>();
        return services;
    }

    public static IServiceCollection AddPdfDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "pdf.index",
                "pdf.extract",
                "pdf.text",
                "pdf.unpack",
                "pdf.render",
                "pdf.outline",
                "pdf.ocr",
                "pdf.latex",
                "pdf.figures",
                "pdf.check",
                "pdf.masks",
                "pdf.model",
                "pdf.config",
                "pdf.cache",
                "pdf.runtime"));
        services.AddScoped<AddressResolver>();
        services.AddScoped<ListDocumentsHandler>();
        services.AddScoped<GetTargetHandler>();
        services.AddScoped<GetDocumentOutlineHandler>();
        services.AddScoped<RunFigureOcrHandler>();
        services.AddScoped<ExtractEquationLatexHandler>();
        services.AddScoped<DeleteTargetHandler>();
        services.AddScoped<AddManualFigureHandler>();
        services.AddScoped<PatchTargetHandler>();
        services.AddScoped<ListFigureMasksHandler>();
        services.AddScoped<AddFigureMaskHandler>();
        services.AddScoped<RemoveFigureMaskHandler>();
        services.AddScoped<ClearFigureMasksHandler>();
        services.AddScoped<AutoMaskFigureLabelsHandler>();
        services.AddScoped<LintDocumentHandler>();
        services.AddScoped<GetCacheStatusHandler>();
        services.AddScoped<ClearCacheHandler>();

        services.AddScoped<GetModelInfoHandler>();
        services.AddScoped<SetModelHandler>();
        services.AddScoped<SetModelThresholdHandler>();
        services.AddScoped<ResetModelHandler>();
        services.AddScoped<GetRuntimeStatusHandler>();
        services.AddScoped<InstallRuntimeHandler>();
        services.AddScoped<UninstallRuntimeHandler>();

        services.AddScoped<IngestPdfHandler>();
        services.AddScoped<RenderPagesHandler>();
        services.AddScoped<ExtractFiguresHandler>();
        services.AddScoped<ExtractTextHandler>();
        services.AddScoped<BundleDocumentHandler>();

        services.AddScoped<GetPdfDefaultsHandler>();
        services.AddScoped<UpdatePdfDefaultsHandler>();
        services.AddScoped<ResetPdfDefaultsHandler>();
        return services;
    }

    public static IServiceCollection AddMediaDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "media.upload",
                "media.library",
                "media.assets",
                "media.optimize",
                "media.cleanup"));
        services.TryAddSingleton<IPdfFigureExtractionPort, NullPdfFigureExtractionPort>();
        services.TryAddSingleton<IImageProcessor, NullImageProcessor>();
        services.AddScoped<AddAssetHandler>();
        services.AddScoped<DiscoverWorkspacePdfsHandler>();
        services.AddScoped<IngestPdfWithCacheHandler>();
        services.AddScoped<ExtractPdfFiguresHandler>();
        services.AddScoped<UnpackPdfHandler>();
        services.AddScoped<GetMediaLibraryHandler>();
        services.AddScoped<GetAssetThumbnailHandler>();
        services.AddScoped<OptimizeMediaImageHandler>();
        return services;
    }

    public static IServiceCollection AddAnalyticsDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "analyze.ingest",
                "analyze.ingestFolder",
                "analyze.live",
                "review.status",
                "review.insights",
                "review.dashboard",
                "review.exam",
                "review.build",
                "review.cram",
                "review.export"));
        services.TryAddSingleton<IReviewScheduler, DynamicMultiplierReviewScheduler>();
        services.AddScoped<RecordAnalysisToScheduleHandler>();
        services.AddScoped<GetDueReviewQueueHandler>();
        services.AddScoped<GetAnalyticsDashboardHandler>();
        services.AddScoped<ManageExamTargetsHandler>();
        services.AddScoped<AnalyzeWebAppHandler>();
        services.AddScoped<DiscoverWebAppsHandler>();
        return services;
    }

    public static IServiceCollection AddVerificationDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor("verify.headless", "verify.static"));
        services.AddScoped<VerifyWebAppHandler>();
        return services;
    }

    public static IServiceCollection AddAgentBridgeDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor("prime.agentsMd", "prime.prompt"));
        services.AddScoped<ExportWorkspaceDocsHandler>();
        services.AddScoped<BuildAgentPromptHandler>();
        services.AddScoped<GetToolchainStatusHandler>();
        services.AddScoped<ReadWorkspaceAgentsContractHandler>();
        return services;
    }

    public static IServiceCollection AddOrchestration(this IServiceCollection services)
    {
        services.AddScoped<ApplyPdfToSpecHandler>();
        services.AddScoped<BatchApplyPdfItemsHandler>();
        services.AddScoped<UnpackPdfToDraftHandler>();
        services.AddScoped<ResolvePdfCitationTargetHandler>();
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "batch.atomic",
                "draft.sync",
                "pdf.applySpec",
                "pdf.batchApply",
                "pdf.unpackDraft",
                "pdf.resolveCitation",
                "review.reconcile"));
        services.AddSingleton<ISchemaTopicContributor, AnalyzeSchemaTopicContributor>();
        services.AddSingleton<ISchemaTopicContributor, VerifySchemaTopicContributor>();
        services.AddScoped<IExternalSessionPreviewProvider, WorkspaceExternalSessionPreviewProvider>();
        services.AddScoped<IPackageWorkspaceStore, WorkspacePackageStoreAdapter>();
        services.AddScoped<IWebAppAnalysisIngestor, WebAppAnalysisIngestor>();
        services.AddScoped<IStudySidecarObserver, WorkspaceStudySidecarObserver>();
        services.AddScoped<ApplySpecHandler>();
        services.AddScoped<BuildWebAppHandler>();
        services.AddScoped<GetDraftCanvasHtmlHandler>();
        services.AddScoped<OpenViewerTargetHandler>();
        services.AddScoped<SyncDraftFromSourceHandler>();
        services.AddScoped<FinalizeDraftHandler>();
        services.AddScoped<ActivateWorkspaceHandler>();
        services.AddScoped<OpenPackageForEditingHandler>();
        services.AddScoped<ExportCoursePackHandler>();
        services.AddScoped<BuildReviewDeckWorkflow>();
        services.AddScoped<BuildCramDeckWorkflow>();
        services.AddScoped<HydrateReviewInsightsWorkflow>();
        services.AddScoped<ReconcileRefKeyWorkflow>();
        services.AddScoped<CreateManagedSessionHandler>();
        services.AddScoped<CheckoutAgentWorkbenchHandler>();
        services.AddScoped<PullSessionMetadataHandler>();
        services.AddScoped<UploadSessionAssetHandler>();
        services.AddScoped<CleanupUploadVaultHandler>();
        services.AddScoped<ScanUnusedSessionAssetsHandler>();
        services.AddScoped<PruneUnusedSessionAssetsHandler>();
        return services;
    }
}
