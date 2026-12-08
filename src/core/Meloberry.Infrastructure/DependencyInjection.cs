using Meloberry.Application.Abstractions;
using Meloberry.Infrastructure.Packaging;
using Meloberry.Infrastructure.Persistence;
using Meloberry.Infrastructure.Services;
using Meloberry.Infrastructure.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        Action<MeloberryStorageOptions>? configure = null)
    {
        var options = new MeloberryStorageOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<IStoragePathProvider>(options);
        services.TryAddSingleton<IHostMetadataProvider>(
            new AssemblyHostMetadataProvider(typeof(DependencyInjection).Assembly, "mby"));
        services.AddSingleton<ChainTransactionManager>();
        services.AddSingleton<IChainTransactionManager>(sp => sp.GetRequiredService<ChainTransactionManager>());
        services.AddSingleton<IWorkingDirectoryProvider, WorkingDirectoryProvider>();
        services.AddSingleton<IIdGenerator, MonotonicTimestampIdGenerator>();
        services.AddSingleton<IContentInspector, FileContentInspector>();
        services.AddSingleton<IDeclarativeSpecLoader, DeclarativeSpecLoader>();
        services.AddSingleton<ISessionManifestParser, SessionManifestParser>();
        services.AddSingleton<SqliteLayoutRepository>();
        services.AddSingleton<ILayoutRepository>(sp => sp.GetRequiredService<SqliteLayoutRepository>());
        services.AddSingleton<IDraftRepository, JsonDraftRepository>();
        services.AddSingleton<IPresetRepository, JsonPresetRepository>();
        services.AddSingleton<ILayoutEditorPageBuilder, LayoutEditorPageBuilder>();
        services.AddSingleton<IDraftCanvasPageBuilder, DraftCanvasPageBuilder>();
        services.AddSingleton<ILocalWebHost, HttpLocalWebHost>();
        services.AddSingleton<IViewerSessionManager, ViewerSessionManager>();
        services.AddSingleton<ISpecIconProvider, EmbeddedSpecIconProvider>();
        services.AddSingleton<IWorkspaceAgentBridgeWriter, WorkspaceAgentBridgeWriter>();
        services.AddSingleton<IWorkspaceSignalWatcher, FileSystemWorkspaceSignalWatcher>();
        services.AddScoped<IWorkspaceRepository, SqliteWorkspaceRepository>();
        services.AddScoped<IPackageExporter, MbypkgExporter>();
        services.AddScoped<IWebAppGenerator, SlidingWebAppGenerator>();
        services.AddScoped<FileBuildSignalWriter>();
        services.AddScoped<IBuildSignalWriter>(sp => sp.GetRequiredService<FileBuildSignalWriter>());
        services.AddScoped<IAnalysisReportStore, AnalysisReportStore>();
        services.AddScoped<IWorkspacePdfDiscoveryService, WorkspacePdfDiscoveryService>();
        services.AddScoped<IHeadlessWebAppVerifier, CdpHeadlessWebAppVerifier>();
        services.AddScoped<IDraftContentValidator, DraftContentValidator>();

        return services;
    }

    public static IServiceCollection AddProcessMelomgExtraction(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, ProcessMelomgAdapter>());
        services.Replace(ServiceDescriptor.Singleton<IMelomgControlPanelManager, ProcessMelomgControlPanelManager>());
        return services;
    }

    public static IServiceCollection AddMutableWorkingDirectory(
        this IServiceCollection services,
        string? initialDirectory = null)
    {
        var provider = new MutableWorkingDirectoryProvider(initialDirectory);
        services.Replace(ServiceDescriptor.Singleton<IWorkingDirectoryProvider>(provider));
        services.Replace(ServiceDescriptor.Singleton<IMutableWorkingDirectoryProvider>(provider));
        return services;
    }
}
