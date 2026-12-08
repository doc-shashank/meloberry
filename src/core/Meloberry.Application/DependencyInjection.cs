using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Json;
using Meloberry.Application.UseCases.Layouts;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Application.UseCases.Presets;
using Meloberry.Application.UseCases.Quizzes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Application;

public static class DependencyInjection
{
    private static readonly Type[] HandlerTypes =
    [
        typeof(EntityAddressResolver),
        typeof(DeleteEntityHandler),
        typeof(CloneEntityHandler),
        typeof(AddAssetHandler),
        typeof(ListAssetsHandler),
        typeof(PruneAssetsHandler),
        typeof(DiscoverWorkspacePdfsHandler),
        typeof(ExtractPdfFiguresHandler),
        typeof(ListWorkspacesHandler),
        typeof(ApplySpecHandler),
        typeof(ScaffoldHandler),
        typeof(PatchEntityHandler),
        typeof(BatchOperationsHandler),
        typeof(LintHandler),
        typeof(InspectEntityHandler),
        typeof(GetPrimeGuideHandler),
        typeof(GetSchemaHandler),
        typeof(GetToolchainStatusHandler),
        typeof(ReadWorkspaceAgentsContractHandler),
        typeof(AnalyzeWebAppHandler),
        typeof(VerifyWebAppHandler),
        typeof(GetLayoutBoundsHandler),
        typeof(SetLayoutPropertyHandler),
        typeof(SaveLayoutProfilesHandler),
        typeof(ResetLayoutProfileHandler),
        typeof(GetLayoutEditorHtmlHandler),
        typeof(ExportPackageHandler),
        typeof(ImportPackageHandler),
        typeof(BuildWebAppHandler),
        typeof(OpenViewerTargetHandler),
        typeof(CloseViewerTargetHandler),
        typeof(GetDraftHandler),
        typeof(GetDraftCanvasHtmlHandler),
        typeof(ReplaceDraftHandler),
        typeof(MutateDraftHandler),
        typeof(BatchDraftMutationsHandler),
        typeof(SyncDraftFromSourceHandler),
        typeof(FinalizeDraftHandler),
        typeof(CheckDraftReadinessHandler),
        typeof(ActivateWorkspaceHandler),
        typeof(OpenPackageForEditingHandler),
        typeof(ListPresetsHandler),
        typeof(SavePresetHandler),
        typeof(DeletePresetHandler),
        typeof(ImportPresetHandler),
        typeof(ExportPresetHandler),
        typeof(ApplyPresetHandler)
    ];

    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IWorkspaceEventBus, InMemoryWorkspaceEventBus>();
        services.TryAddSingleton<ISignalPolicy>(_ => new DefaultSignalPolicy());
        services.TryAddSingleton<IPdfFigureExtractionPort, NullPdfFigureExtractionPort>();
        services.TryAddSingleton<IMelomgControlPanelManager, NullMelomgControlPanelManager>();
        foreach (var type in HandlerTypes) services.AddScoped(type);
        return services;
    }
}
