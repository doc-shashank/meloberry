using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Application.Layouts;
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
using Meloberry.Application.Workspaces.Presets;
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
            .AddLayoutsDomain()
            .AddWebAppDomain()
            .AddPackagingDomain()
            .AddPdfDomain()
            .AddMediaDomain()
            .AddAnalyticsDomain()
            .AddVerificationDomain()
            .AddAgentBridgeDomain()
            .AddLanSyncDomain()
            .AddOrchestration();

    public static IServiceCollection AddKernel(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKernelDiagnostics>(NullKernelDiagnostics.Instance);
        services.TryAddSingleton<IOpenSourceNoticeProvider, EmbeddedOpenSourceNoticeProvider>();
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
                "lint.check"));
        services.TryAddSingleton<IContentSpecRegistry>(ContentSpecRegistry.Default);
        services.AddScoped<LintHandler>();
        services.AddScoped<GetSchemaHandler>();
        return services;
    }

    public static IServiceCollection AddWorkspacesDomain(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "session.list",
                "session.create",
                "session.info",
                "session.update",
                "session.save",
                "session.exportIr",
                "session.checkout",
                "session.taxonomy",
                "preset",
                "preset.mbypreset",
                "check.readiness"));
        services.AddSingleton<ISchemaTopicContributor, PresetSchemaTopicContributor>();
        services.AddScoped<ManagedSessionResolver>();
        services.AddScoped<ListTaxonomyHandler>();
        services.AddScoped<PruneOrphanTaxonomyHandler>();
        services.AddScoped<EntityAddressResolver>();
        services.AddScoped<WorkspaceMediaAdapter>();
        services.AddScoped<IWorkspaceDirectoryResolver>(sp => sp.GetRequiredService<WorkspaceMediaAdapter>());
        services.AddScoped<IWorkspaceEntityLintResolver, WorkspaceEntityLintResolver>();
        services.AddScoped<ListWorkspacesHandler>();
        services.AddScoped<WorkspaceApplyHandler>();
        services.AddScoped<GetSessionEditorHandler>();
        services.AddScoped<MutateSessionAuthoringHandler>();
        services.AddScoped<CheckSessionReadinessHandler>();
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
        services.AddScoped<GetModelCatalogHandler>();
        services.AddScoped<SelectCatalogModelHandler>();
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
                "review.ingest",
                "review.ingestFolder",
                "review.report",
                "review.status",
                "review.insights",
                "review.dashboard",
                "review.exams",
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

    public static IServiceCollection AddLanSyncDomain(this IServiceCollection services)
    {
        services.TryAddSingleton<ILanSyncPairingTicketStore, InMemoryLanSyncPairingTicketStore>();
        services.AddScoped<GetLanSyncStatusHandler>();
        services.AddScoped<SetLanSyncEnabledHandler>();
        services.AddScoped<StartPairingTicketHandler>();
        services.AddScoped<ExchangePairingPinHandler>();
        services.AddScoped<ListPairedDevicesHandler>();
        services.AddScoped<RevokePairedDeviceHandler>();
        return services;
    }

    public static IServiceCollection AddOrchestration(this IServiceCollection services)
    {
        services.AddScoped<ApplyPdfToSpecHandler>();
        services.AddScoped<BatchApplyPdfItemsHandler>();
        services.AddScoped<UnpackPdfToSessionHandler>();
        services.AddScoped<ResolvePdfCitationTargetHandler>();
        services.AddSingleton<IEngineCapabilityContributor>(_ =>
            new StaticEngineCapabilityContributor(
                "batch.atomic",
                "pdf.applySpec",
                "pdf.batchApply",
                "pdf.unpackSession",
                "pdf.resolveCitation",
                "review.reconcile"));
        services.AddSingleton<ISchemaTopicContributor, ReviewSchemaTopicContributor>();
        services.AddScoped<IExternalSessionPreviewProvider, WorkspaceExternalSessionPreviewProvider>();
        services.AddScoped<IPackageWorkspaceStore, WorkspacePackageStoreAdapter>();
        services.AddScoped<IWebAppAnalysisIngestor, WebAppAnalysisIngestor>();
        services.AddScoped<ValidateAnalysisReportTargetsWorkflow>();
        services.AddScoped<IStudySidecarObserver, WorkspaceStudySidecarObserver>();
        services.AddScoped<ApplySpecHandler>();
        services.AddScoped<BuildWebAppHandler>();
        services.AddScoped<GetSessionCanvasHtmlHandler>();
        services.AddScoped<OpenViewerTargetHandler>();
        services.AddScoped<ActivateWorkspaceHandler>();
        services.AddScoped<OpenPackageForEditingHandler>();
        services.AddScoped<ExportCoursePackHandler>();
        services.AddScoped<BuildReviewDeckWorkflow>();
        services.AddScoped<BuildCramDeckWorkflow>();
        services.AddScoped<HydrateReviewInsightsWorkflow>();
        services.AddScoped<ReconcileRefKeyWorkflow>();
        services.AddScoped<CreateManagedSessionHandler>();
        services.AddScoped<DeleteManagedSessionHandler>();
        services.AddScoped<CheckoutAgentWorkbenchHandler>();
        services.AddScoped<PullSessionMetadataHandler>();
        services.AddScoped<UploadSessionAssetHandler>();
        services.AddScoped<CleanupUploadVaultHandler>();
        services.AddScoped<ScanUnusedSessionAssetsHandler>();
        services.AddScoped<PruneUnusedSessionAssetsHandler>();
        services.AddScoped<LanSyncOrchestrator>();
        services.AddScoped<ILanSyncOrchestrator>(sp => sp.GetRequiredService<LanSyncOrchestrator>());
        return services;
    }
}
