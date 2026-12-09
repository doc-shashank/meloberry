using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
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
            .AddMediaDomain()
            .AddAnalyticsDomain()
            .AddAgentBridgeDomain()
            .AddOrchestration();

    public static IServiceCollection AddKernel(this IServiceCollection services)
    {
        services.TryAddSingleton<IWorkspaceEventBus, InMemoryWorkspaceEventBus>();
        services.TryAddSingleton<ISignalPolicy>(_ => new DefaultSignalPolicy());
        return services;
    }

    public static IServiceCollection AddContentSpecsDomain(this IServiceCollection services)
    {
        services.AddScoped<LintHandler>();
        services.AddScoped<GetSchemaHandler>();
        return services;
    }

    public static IServiceCollection AddWorkspacesDomain(this IServiceCollection services)
    {
        services.AddScoped<EntityAddressResolver>();
        services.AddScoped<DeleteEntityHandler>();
        services.AddScoped<CloneEntityHandler>();
        services.AddScoped<ListWorkspacesHandler>();
        services.AddScoped<ApplySpecHandler>();
        services.AddScoped<PatchEntityHandler>();
        services.AddScoped<InspectEntityHandler>();
        return services;
    }

    public static IServiceCollection AddDraftingDomain(this IServiceCollection services)
    {
        services.AddScoped<ScaffoldHandler>();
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
        services.AddScoped<GetLayoutBoundsHandler>();
        services.AddScoped<SetLayoutPropertyHandler>();
        services.AddScoped<SaveLayoutProfilesHandler>();
        services.AddScoped<ResetLayoutProfileHandler>();
        services.AddScoped<GetLayoutEditorHtmlHandler>();
        return services;
    }

    public static IServiceCollection AddWebAppDomain(this IServiceCollection services)
    {
        services.AddScoped<BuildWebAppHandler>();
        services.AddScoped<CloseViewerTargetHandler>();
        services.AddScoped<GetDraftCanvasHtmlHandler>();
        return services;
    }

    public static IServiceCollection AddPackagingDomain(this IServiceCollection services)
    {
        services.AddScoped<ExportPackageHandler>();
        services.AddScoped<ImportPackageHandler>();
        return services;
    }

    public static IServiceCollection AddMediaDomain(this IServiceCollection services)
    {
        services.TryAddSingleton<IPdfFigureExtractionPort, NullPdfFigureExtractionPort>();
        services.TryAddSingleton<IMelomgControlPanelManager, NullMelomgControlPanelManager>();
        services.AddScoped<AddAssetHandler>();
        services.AddScoped<ListAssetsHandler>();
        services.AddScoped<PruneAssetsHandler>();
        services.AddScoped<DiscoverWorkspacePdfsHandler>();
        services.AddScoped<ExtractPdfFiguresHandler>();
        return services;
    }

    public static IServiceCollection AddAnalyticsDomain(this IServiceCollection services)
    {
        services.AddScoped<AnalyzeWebAppHandler>();
        services.AddScoped<VerifyWebAppHandler>();
        return services;
    }

    public static IServiceCollection AddAgentBridgeDomain(this IServiceCollection services)
    {
        services.AddScoped<GetPrimeGuideHandler>();
        services.AddScoped<GetToolchainStatusHandler>();
        services.AddScoped<ReadWorkspaceAgentsContractHandler>();
        return services;
    }

    public static IServiceCollection AddOrchestration(this IServiceCollection services)
    {
        services.AddScoped<BatchOperationsHandler>();
        services.AddScoped<OpenViewerTargetHandler>();
        services.AddScoped<SyncDraftFromSourceHandler>();
        services.AddScoped<FinalizeDraftHandler>();
        services.AddScoped<ActivateWorkspaceHandler>();
        services.AddScoped<OpenPackageForEditingHandler>();
        return services;
    }
}
