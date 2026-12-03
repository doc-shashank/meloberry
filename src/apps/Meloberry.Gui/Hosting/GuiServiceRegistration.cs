using Meloberry.Application;
using Meloberry.Application.Abstractions;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Mcp;
using Meloberry.Infrastructure;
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
    public string? MelomgExecutablePath { get; set; }
    public bool EnableMcpServer { get; set; } = true;
    public int McpPort { get; set; } = 47821;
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
            if (!string.IsNullOrWhiteSpace(options.MelomgExecutablePath))
                infra.MelomgExecutablePath = Path.GetFullPath(options.MelomgExecutablePath);
        });

        services.AddMutableWorkingDirectory(options.InitialWorkspaceDirectory);

        // Decoupled WinRT-free subprocess bridge to standalone melomg.exe (--json)
        services.AddProcessMelomgExtraction();

        services.Replace(ServiceDescriptor.Singleton<IHostMetadataProvider>(
            new AssemblyHostMetadataProvider(typeof(GuiServiceRegistration).Assembly, "Meloberry.Gui")));
        services.Replace(ServiceDescriptor.Singleton<ISignalPolicy>(new DefaultSignalPolicy(isAutoSignalEnabled: true)));
        services.Replace(ServiceDescriptor.Scoped<IBuildSignalWriter, GuiEventSignalWriter>());

        services.AddSingleton<LocalServerSessionStore>();
        services.AddSingleton<WorkspaceEventBridge>();
        services.AddSingleton<GuiMcpToolDispatcher>();
        services.AddSingleton<GuiMcpHttpServer>(sp => new GuiMcpHttpServer(
            sp.GetRequiredService<GuiMcpToolDispatcher>(),
            sp.GetRequiredService<IHostMetadataProvider>(),
            enabled: options.EnableMcpServer,
            requestedPort: options.McpPort));
        services.AddSingleton<IMcpServerStatusProvider>(sp => sp.GetRequiredService<GuiMcpHttpServer>());
        services.AddSingleton<RpcRouter>();

        RegisterController<WorkflowRpcController>(services, WorkflowRpcController.SupportedMethods);
        RegisterController<WorkspaceRpcController>(services, WorkspaceRpcController.SupportedMethods);
        RegisterController<DraftRpcController>(services, DraftRpcController.SupportedMethods);
        RegisterController<BuildRpcController>(services, BuildRpcController.SupportedMethods);
        RegisterController<LayoutRpcController>(services, LayoutRpcController.SupportedMethods);
        RegisterController<MelomgRpcController>(services, MelomgRpcController.SupportedMethods);
        RegisterController<ShellRpcController>(services, ShellRpcController.SupportedMethods);
        RegisterController<McpRpcController>(services, McpRpcController.SupportedMethods);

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
