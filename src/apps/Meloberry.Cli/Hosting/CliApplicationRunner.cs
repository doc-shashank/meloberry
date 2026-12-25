using Meloberry.Application;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Commands;
using Meloberry.Cli.GuiEditor;
using Meloberry.Cli.Parsing;
using Meloberry.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Cli.Hosting;

public static class CliServiceRegistration
{
    internal static readonly CliCommand[] RegisteredCommands =
    [
        new PrimeCliCommand(),
        new SpecCliCommand(),
        new SessionCliCommand(),
        new MediaCliCommand(),
        new PresetCliCommand(),
        new PdfCliCommand(),
        new DraftCliCommand(),
        new CheckCliCommand(),
        new BuildCliCommand(),
        new PkgCliCommand(),
        new LayoutCliCommand(),
        new VerifyCliCommand(),
        new AnalyzeCliCommand(),
        new ReviewCliCommand(),
        new VersionCliCommand()
    ];

    public static IServiceCollection AddCli(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<IHostMetadataProvider>(sp =>
            new AssemblyHostMetadataProvider(
                typeof(CliApplicationRunner).Assembly,
                "mby",
                sp.GetServices<IEngineCapabilityContributor>())));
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
    public static ServiceProvider BuildServiceProvider(string? appDataDirectory = null, bool isTempAppData = false)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts =>
        {
            if (!string.IsNullOrWhiteSpace(appDataDirectory))
            {
                opts.AppDataDirectory = Path.GetFullPath(appDataDirectory);
                opts.OnnxBaseDirectory = isTempAppData
                    ? Path.Combine(Meloberry.Infrastructure.Kernel.MeloberryStorageOptions.CanonicalDefaultAppDataDirectory, "onnx")
                    : null;
            }
        });
        services.AddCli();
        return services.BuildServiceProvider();
    }

    public static async Task<int> ExecuteAsync(
        string[] args, IConsole console, string? appDataDirectory = null, CancellationToken cancellationToken = default)
    {
        var extracted = ExtractAppDataArgs(args);
        if (extracted.HasConflict)
        {
            bool jsonMode = args.TakeWhile(a => a != "--").Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) ||
                            string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "1", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "true", StringComparison.OrdinalIgnoreCase);
            return CliResultExtensions.WriteValidationError(
                console,
                "Cli.InvalidArgs",
                "Options '--app-data' and '--app-data-temp' are mutually exclusive.",
                jsonMode);
        }

        string? effectiveDir = appDataDirectory ?? extracted.Directory;
        bool isTemp = appDataDirectory is null && extracted.IsTemp;

        using var provider = BuildServiceProvider(effectiveDir, isTemp);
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

    private readonly record struct ExtractedAppData(string? Directory, bool IsTemp, bool HasConflict);

    private static ExtractedAppData ExtractAppDataArgs(string[] args)
    {
        string? fullOverride = null;
        string? tempOverride = null;
        bool sawFull = false;
        bool sawTemp = false;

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
                sawFull = true;
                if (eqIdx >= 0)
                    fullOverride = rawOpt[(eqIdx + 1)..];
                else if (i + 1 < args.Length)
                    fullOverride = args[++i];
            }
            else if (opt == "app-data-temp")
            {
                sawTemp = true;
                if (eqIdx >= 0)
                    tempOverride = rawOpt[(eqIdx + 1)..];
                else if (i + 1 < args.Length)
                    tempOverride = args[++i];
            }
            else if (eqIdx < 0 && KnownValueOptions.Contains(opt))
            {
                if (i + 1 < args.Length) i++;
            }
        }

        if (sawFull && sawTemp)
            return new ExtractedAppData(null, false, HasConflict: true);
        if (!string.IsNullOrWhiteSpace(fullOverride))
            return new ExtractedAppData(fullOverride, IsTemp: false, HasConflict: false);
        if (!string.IsNullOrWhiteSpace(tempOverride))
            return new ExtractedAppData(tempOverride, IsTemp: true, HasConflict: false);

        var envFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        if (!string.IsNullOrWhiteSpace(envFull))
            return new ExtractedAppData(envFull, IsTemp: false, HasConflict: false);

        var envTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        if (!string.IsNullOrWhiteSpace(envTemp))
            return new ExtractedAppData(envTemp, IsTemp: true, HasConflict: false);

        return new ExtractedAppData(null, IsTemp: false, HasConflict: false);
    }
}
