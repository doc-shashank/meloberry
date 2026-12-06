using Meloberry.Application;
using Meloberry.Application.Abstractions;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Commands;
using Meloberry.Cli.GuiEditor;
using Meloberry.Cli.Parsing;
using Meloberry.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Cli.Hosting;

public static class CliServiceRegistration
{
    internal static readonly CliCommand[] RegisteredCommands =
    [
        new ApplyCliCommand(),
        new ScaffoldCliCommand(),
        new PatchCliCommand(),
        new CloneCliCommand(),
        new AssetCliCommand(),
        new BatchCliCommand(),
        new RmCliCommand(),
        new BuildCliCommand(),
        new PkgCliCommand(),
        new LayoutCliCommand(),
        new AnalyzeCliCommand(),
        new PrimeCliCommand(),
        new SpecCliCommand(),
        new DraftCliCommand(),
        new PresetCliCommand(),
        new PdfCliCommand(),
        new GetCliCommand(),
        new LsCliCommand(),
        new CheckCliCommand(),
        new VersionCliCommand()
    ];

    public static IServiceCollection AddCli(this IServiceCollection services)
    {
        services.AddSingleton<IHostMetadataProvider>(
            new AssemblyHostMetadataProvider(typeof(CliApplicationRunner).Assembly, "mby"));
        services.AddSingleton<ISignalPolicy, EnvironmentSignalPolicy>();
        services.AddSingleton<ILocalPreviewHost, LocalPreviewHost>();
        services.AddSingleton<CommandDispatcher>();

        foreach (var cmd in RegisteredCommands)
        {
            services.AddSingleton(cmd);
            services.AddScoped(cmd.Descriptor.HandlerType);
        }

        return services;
    }
}

public static class CliApplicationRunner
{
    public static ServiceProvider BuildServiceProvider(string? appDataDirectory = null)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts =>
        {
            if (!string.IsNullOrWhiteSpace(appDataDirectory))
                opts.AppDataDirectory = Path.GetFullPath(appDataDirectory);
        });
        services.AddProcessMelomgExtraction();
        services.AddCli();
        return services.BuildServiceProvider();
    }

    public static async Task<int> ExecuteAsync(
        string[] args, IConsole console, string? appDataDirectory = null, CancellationToken cancellationToken = default)
    {
        using var provider = BuildServiceProvider(appDataDirectory ?? ExtractAppDataArg(args));
        return await ExecuteWithProviderAsync(args, console, provider, cancellationToken);
    }

    public static Task<int> ExecuteWithProviderAsync(
        string[] args, IConsole console, IServiceProvider provider, CancellationToken cancellationToken = default)
    {
        var dispatcher = provider.GetRequiredService<CommandDispatcher>();
        return dispatcher.ExecuteAsync(args, console, cancellationToken);
    }

    private static readonly HashSet<string> KnownValueOptions =
        CommandDispatcher.BuildKnownValueOptions(CliServiceRegistration.RegisteredCommands);

    private static string? ExtractAppDataArg(string[] args)
    {
        string? resolved = null;
        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token == "--") break;
            if (token == "-o")
            {
                if (i + 1 < args.Length) i++;
                continue;
            }
            if (!token.StartsWith("--", StringComparison.Ordinal))
                continue;

            var rawOpt = token[2..];
            var eqIdx = rawOpt.IndexOf('=');
            var opt = (eqIdx >= 0 ? rawOpt[..eqIdx] : rawOpt).ToLowerInvariant();
            if (opt == "app-data")
            {
                if (eqIdx >= 0)
                    resolved = rawOpt[(eqIdx + 1)..];
                else if (i + 1 < args.Length)
                    resolved = args[++i];
            }
            else if (eqIdx < 0 && KnownValueOptions.Contains(opt))
            {
                if (i + 1 < args.Length) i++;
            }
        }
        return !string.IsNullOrWhiteSpace(resolved) ? resolved : Environment.GetEnvironmentVariable("MBY_APP_DATA");
    }
}
