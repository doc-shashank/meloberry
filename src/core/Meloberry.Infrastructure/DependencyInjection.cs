using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Packaging;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Infrastructure.AgentBridge;
using Meloberry.Infrastructure.Analytics;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.LanSync;
using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Orchestration;
using Meloberry.Infrastructure.Packaging;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Configuration;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Extraction;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Verification;
using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.Workspaces;
using Meloberry.Infrastructure.Workspaces.Presets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        Action<MeloberryStorageOptions>? configure = null,
        Action<PdfInfrastructureOptions>? configurePdf = null,
        Action<AgentBridgeOptions>? configureAgentBridge = null) =>
        services
            .AddInfrastructureKernel(configure)
            .AddInfrastructureContentSpecsDomain()
            .AddInfrastructureWorkspacesDomain()
            .AddInfrastructureLayoutsDomain()
            .AddInfrastructureWebAppDomain()
            .AddInfrastructurePackagingDomain()
            .AddInfrastructurePdfDomain(configurePdf)
            .AddInfrastructureMediaDomain()
            .AddInfrastructureAnalyticsDomain()
            .AddInfrastructureVerificationDomain()
            .AddInfrastructureAgentBridgeDomain(configureAgentBridge)
            .AddInfrastructureLanSyncDomain();

    public static IServiceCollection AddInfrastructureKernel(
        this IServiceCollection services,
        Action<MeloberryStorageOptions>? configure = null)
    {
        var options = new MeloberryStorageOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<IStoragePathProvider>(options);
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<IKernelDiagnostics, KernelDiagnosticsSink>());
        services.AddSingleton<SqliteAppSettingsStore>();
        services.TryAddSingleton<IHostMetadataProvider>(sp =>
            new AssemblyHostMetadataProvider(
                typeof(DependencyInjection).Assembly,
                "mby",
                sp.GetServices<IEngineCapabilityContributor>()));
        services.AddSingleton<ChainTransactionManager>();
        services.AddSingleton<IChainTransactionManager>(sp => sp.GetRequiredService<ChainTransactionManager>());
        services.AddSingleton<IWorkingDirectoryProvider, WorkingDirectoryProvider>();
        services.AddSingleton<IIdGenerator, MonotonicTimestampIdGenerator>();
        return services;
    }

    public static IServiceCollection AddInfrastructureContentSpecsDomain(this IServiceCollection services)
    {
        services.AddSingleton<ISessionIrLoader, SessionIrLoader>();
        services.AddSingleton<ISpecIconProvider, EmbeddedSpecIconProvider>();
        services.AddSingleton<ISidecarFileReader, FileSystemSidecarFileReader>();
        return services;
    }

    public static IServiceCollection AddInfrastructureWorkspacesDomain(this IServiceCollection services)
    {
        services.AddSingleton<IAppSettingsSchemaContributor, WorkspacesAppSettingsSchemaContributor>();
        services.AddSingleton<WorkspaceSessionDbStore>();
        services.AddSingleton<SqliteWorkspaceCatalogStore>();
        services.AddSingleton<ITaxonomyRegistryStore, SqliteTaxonomyRegistryStore>();
        services.AddSingleton<IPresetRepository, JsonPresetRepository>();
        services.AddScoped<IWorkspaceRepository, SqliteWorkspaceRepository>();
        return services;
    }

    public static IServiceCollection AddInfrastructureLayoutsDomain(this IServiceCollection services)
    {
        services.AddSingleton<IAppSettingsSchemaContributor, LayoutsAppSettingsSchemaContributor>();
        services.AddSingleton<ILayoutRepository, SqliteLayoutRepository>();
        services.AddSingleton<ILayoutEditorPageBuilder, LayoutEditorPageBuilder>();
        services.AddSingleton<ILayoutEditorHost, HttpLayoutEditorHost>();
        return services;
    }

    public static IServiceCollection AddInfrastructureWebAppDomain(this IServiceCollection services)
    {
        services.AddSingleton<ILayoutPreviewAssetsProvider, WebAppPreviewAssetsProvider>();
        services.AddSingleton<IDraftCanvasPageBuilder, DraftCanvasPageBuilder>();
        services.AddSingleton<ILocalWebHost, HttpLocalWebHost>();
        services.AddSingleton<IViewerSessionManager, ViewerSessionManager>();
        services.AddScoped<IWebAppGenerator, SlidingWebAppGenerator>();
        return services;
    }

    public static IServiceCollection AddInfrastructurePackagingDomain(this IServiceCollection services)
    {
        services.AddScoped<IPackageExporter, MbypkgExporter>();
        return services;
    }

    public static IServiceCollection AddInfrastructurePdfDomain(
        this IServiceCollection services,
        Action<PdfInfrastructureOptions>? configurePdf = null)
    {
        services.AddSingleton(sp =>
        {
            var storage = sp.GetService<MeloberryStorageOptions>();
            var pdfOptions = new PdfInfrastructureOptions();
            if (storage is not null)
            {
                if (!string.IsNullOrWhiteSpace(storage.AppDataDirectory))
                    pdfOptions.AppDataDirectory = storage.AppDataDirectory;
                if (!string.IsNullOrWhiteSpace(storage.OnnxBaseDirectory))
                    pdfOptions.OnnxBaseDirectory = storage.OnnxBaseDirectory;
            }
            configurePdf?.Invoke(pdfOptions);
            return pdfOptions;
        });

        services.AddSingleton<IAppSettingsSchemaContributor, PdfAppSettingsSchemaContributor>();
        services.AddSingleton<IPdfWorkspaceFileSystem, PdfWorkspaceFileSystem>();
        services.AddSingleton<PdfSettingsDatabase>();

        services.AddSingleton<IQaOverlayStore, FileSystemQaOverlayStore>();
        services.AddSingleton<IDocumentCacheStore, DocumentCacheStore>();
        services.AddScoped<IDocumentWorkspaceRepository, SqliteDocumentWorkspaceRepository>();

        services.AddSingleton<OnnxProtobufEngine>();
        services.AddSingleton<IOnnxModelInspector>(sp => sp.GetRequiredService<OnnxProtobufEngine>());
        services.AddSingleton<NativeOnnxRuntimeSessionHost>();
        services.AddSingleton<OnnxRuntimeManager>();
        services.AddSingleton<IOnnxRuntimeManager>(sp => sp.GetRequiredService<OnnxRuntimeManager>());
        services.AddSingleton<LayoutModelCatalogService>();
        services.AddSingleton<ILayoutModelCatalogService>(sp => sp.GetRequiredService<LayoutModelCatalogService>());
        services.AddSingleton<SqliteModelSettingsRepository>();
        services.AddSingleton<IModelSettingsRepository>(sp => sp.GetRequiredService<SqliteModelSettingsRepository>());

        services.AddSingleton<IPdfPasswordVault, InMemoryPdfPasswordVault>();
        services.AddSingleton<IPdfOutlineExtractor, PdfiumOutlineExtractor>();
        services.AddSingleton<IPdfPageRenderer, PdfiumPageRenderer>();
        services.AddSingleton<HybridOnnxPdfIngestionEngine>();
        services.AddSingleton<IPdfIngestionEngine>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IFigureLabelDetector>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IPdfOcrEngine, WindowsOcrAdapter>();
        services.AddSingleton<IEquationLatexExtractor, FormulaToLatexConverter>();
        services.AddSingleton<IPdfTextExtractor, PdfTextStructureExtractor>();
        services.AddSingleton<IPdfTableExtractor, PdfTableStructureExtractor>();
        services.AddSingleton<IPdfVectorExporter, PdfVectorSvgExporter>();
        services.AddSingleton<ISubPanelDetector, SubPanelDetector>();

        services.AddSingleton<PngJpegFigureExtractor>();
        services.AddSingleton<IFigureImageExtractor>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());
        services.AddSingleton<IPageSnapshotExporter>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());

        services.AddSingleton<IPdfDefaultsRepository, SqlitePdfDefaultsRepository>();
        return services;
    }

    public static IServiceCollection AddInfrastructureMediaDomain(this IServiceCollection services)
    {
        services.AddSingleton<IAppSettingsSchemaContributor, MediaAppSettingsSchemaContributor>();
        services.AddSingleton<FileContentInspector>();
        services.AddSingleton<IContentInspector>(sp => sp.GetRequiredService<FileContentInspector>());
        services.AddSingleton<IStoredAssetVerifier>(sp => sp.GetRequiredService<FileContentInspector>());
        services.AddSingleton<IUploadVaultStore, SqliteUploadVaultStore>();
        services.Replace(ServiceDescriptor.Singleton<IImageProcessor, NativeImageProcessor>());
        services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, InProcessPdfExtractionAdapter>());
        services.AddScoped<IWorkspacePdfDiscoveryService, WorkspacePdfDiscoveryService>();
        return services;
    }

    public static IServiceCollection AddInfrastructureAnalyticsDomain(this IServiceCollection services)
    {
        services.AddSingleton<IReviewScheduleStore, SqliteReviewScheduleStore>();
        services.AddScoped<IAnalysisReportStore, AnalysisReportStore>();
        return services;
    }

    public static IServiceCollection AddInfrastructureVerificationDomain(this IServiceCollection services)
    {
        services.AddScoped<IHeadlessWebAppVerifier, CdpHeadlessWebAppVerifier>();
        return services;
    }

    public static IServiceCollection AddInfrastructureAgentBridgeDomain(
        this IServiceCollection services,
        Action<AgentBridgeOptions>? configureAgentBridge = null)
    {
        var agentBridgeOptions = new AgentBridgeOptions();
        configureAgentBridge?.Invoke(agentBridgeOptions);
        services.AddSingleton(agentBridgeOptions);
        services.AddSingleton<ICliExecutableResolver, CliExecutableResolver>();
        services.AddSingleton<IAgentBridgeFileStore, FileSystemAgentBridgeFileStore>();
        return services;
    }

    public static IServiceCollection AddInfrastructureLanSyncDomain(this IServiceCollection services)
    {
        services.AddSingleton<IAppSettingsSchemaContributor, LanSyncAppSettingsSchemaContributor>();
        services.AddSingleton<ILanSyncCertificateProvider, SelfSignedTlsCertificateStore>();
        services.AddSingleton<IMdnsAdvertiser, MdnsServiceAdvertiser>();
        services.AddSingleton<ILanSyncHostService, LanSyncTlsServer>();
        services.AddScoped<ILanSyncDeviceStore, SqliteLanSyncDeviceStore>();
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
