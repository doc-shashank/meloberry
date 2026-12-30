using Meloberry.Application;
using Meloberry.Application.Kernel;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Gui.Hosting;

public sealed class GuiHostOptions
{
    public string? AppDataDirectory { get; set; }
    public string? InitialWorkspaceDirectory { get; set; }
    public bool BorderlessChrome { get; set; }
    public string? WebAssetsDirectory { get; set; }
    public int? CdpPort { get; set; }
}

public static class GuiServiceRegistration
{
    private sealed class GuiRpcCapabilityContributor(IEnumerable<RpcControllerRegistration> registrations) : IEngineCapabilityContributor
    {
        public IEnumerable<string> GetCapabilities() => registrations.SelectMany(r => r.Methods);
    }

    public static IServiceCollection AddMeloberryGui(
        this IServiceCollection services,
        Action<GuiHostOptions>? configure = null)
    {
        var options = new GuiHostOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddApplication();
        services.AddInfrastructure(
            configure: infra =>
            {
                if (!string.IsNullOrWhiteSpace(options.AppDataDirectory))
                    infra.AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
            },
            configurePdf: pdf =>
            {
                pdf.OnnxSessionIdleTimeout = TimeSpan.FromMinutes(2);
            });

        services.AddMutableWorkingDirectory(options.InitialWorkspaceDirectory);

        services.AddSingleton<IEngineCapabilityContributor>(sp =>
            new GuiRpcCapabilityContributor(sp.GetServices<RpcControllerRegistration>()));
        services.Replace(ServiceDescriptor.Singleton<IHostMetadataProvider>(sp =>
            new AssemblyHostMetadataProvider(
                typeof(GuiServiceRegistration).Assembly,
                "Meloberry.Gui",
                sp.GetServices<IEngineCapabilityContributor>())));

        services.AddSingleton<ApprovedAssetPathRegistry>();
        services.AddScoped<AssetPathConfinement>();
        services.AddSingleton<RpcRouter>();

        RegisterController<WorkflowRpcController>(services, WorkflowRpcController.SupportedMethods);
        RegisterController<PackageRpcController>(services, PackageRpcController.SupportedMethods);
        RegisterController<SessionRpcController>(services, SessionRpcController.SupportedMethods);
        RegisterController<WorkspaceRpcController>(services, WorkspaceRpcController.SupportedMethods);
        RegisterController<AuthoringRpcController>(services, AuthoringRpcController.SupportedMethods);
        RegisterController<LayoutRpcController>(services, LayoutRpcController.SupportedMethods);
        RegisterController<PdfRpcController>(services, PdfRpcController.SupportedMethods);
        RegisterController<MediaRpcController>(services, MediaRpcController.SupportedMethods);
        RegisterController<ReviewRpcController>(services, ReviewRpcController.SupportedMethods);
        RegisterController<AnalyticsRpcController>(services, AnalyticsRpcController.SupportedMethods);
        RegisterController<ShellRpcController>(services, ShellRpcController.SupportedMethods);
        RegisterController<LanSyncRpcController>(services, LanSyncRpcController.SupportedMethods);

        return services;
    }

    private static void RegisterController<TController>(
        IServiceCollection services,
        IReadOnlyList<string> methods) where TController : class, IRpcController
    {
        services.AddScoped<TController>();
        services.AddSingleton(new RpcControllerRegistration(typeof(TController), methods));
    }
}
