using Meloberry.Application;
using Meloberry.Application.Abstractions;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Infrastructure;
using Meloberry.Integrations.Melomg;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Gui.Hosting;

public sealed class GuiHostOptions
{
    public string? AppDataDirectory { get; set; }
    public string? InitialWorkspaceDirectory { get; set; }
    public bool AutoInstallMelomgRuntime { get; set; }
    public bool BorderlessChrome { get; set; }
    public string? WebAssetsDirectory { get; set; }
}

public static class GuiServiceRegistration
{
    public static IServiceCollection AddMeloberryGui(
        this IServiceCollection services,
        Action<GuiHostOptions>? configure = null)
    {
        var options = new GuiHostOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddApplication();
        services.AddInfrastructure(infra =>
        {
            if (!string.IsNullOrWhiteSpace(options.AppDataDirectory))
                infra.AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
        });

        var workingDirProvider = new GuiWorkingDirectoryProvider(options.InitialWorkspaceDirectory);
        services.Replace(ServiceDescriptor.Singleton<IWorkingDirectoryProvider>(workingDirProvider));
        services.AddSingleton<IActiveWorkspaceDirectory>(workingDirProvider);

        services.AddMelomgIntegration(melomg =>
        {
            if (!string.IsNullOrWhiteSpace(options.AppDataDirectory))
                melomg.AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
            melomg.AutoInstallRuntime = options.AutoInstallMelomgRuntime;
        });

        services.Replace(ServiceDescriptor.Singleton<IHostMetadataProvider>(
            new AssemblyHostMetadataProvider(typeof(GuiServiceRegistration).Assembly, "Meloberry.Gui")));
        services.Replace(ServiceDescriptor.Singleton<ISignalPolicy>(new DefaultSignalPolicy(isAutoSignalEnabled: true)));
        services.Replace(ServiceDescriptor.Scoped<IBuildSignalWriter, GuiEventSignalWriter>());

        services.AddSingleton<LocalServerSessionStore>();
        services.AddSingleton<RpcRouter>();

        RegisterController<WorkspaceRpcController>(services, WorkspaceRpcController.SupportedMethods);
        RegisterController<DraftRpcController>(services, DraftRpcController.SupportedMethods);
        RegisterController<BuildRpcController>(services, BuildRpcController.SupportedMethods);
        RegisterController<LayoutRpcController>(services, LayoutRpcController.SupportedMethods);
        RegisterController<MelomgRpcController>(services, MelomgRpcController.SupportedMethods);
        RegisterController<ShellRpcController>(services, ShellRpcController.SupportedMethods);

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
