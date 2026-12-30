using Meloberry.Application;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Commands;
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
        new PresetCliCommand(),
        new PdfCliCommand(),
        new CheckCliCommand(),
        new BuildCliCommand(),
        new PkgCliCommand(),
        new ReviewCliCommand()
    ];

    private sealed class CliCommandCapabilityContributor(IEnumerable<CliCommand> commands) : IEngineCapabilityContributor
    {
        public IEnumerable<string> GetCapabilities()
        {
            foreach (var cmd in commands)
            {
                var verb = cmd.Descriptor.Verb;
                var subs = cmd.Descriptor.Subcommands;
                if (subs is { Count: > 0 })
                {
                    foreach (var sub in subs.Keys)
                        yield return $"{verb}.{sub.Replace(' ', '.')}";
                }
                else
                {
                    yield return verb;
                }
            }
        }
    }

    public static IServiceCollection AddCli(this IServiceCollection services)
    {
        services.AddSingleton<IEngineCapabilityContributor>(sp =>
            new CliCommandCapabilityContributor(sp.GetServices<CliCommand>()));
        services.Replace(ServiceDescriptor.Singleton<IHostMetadataProvider>(sp =>
            new AssemblyHostMetadataProvider(
                typeof(CliApplicationRunner).Assembly,
                "mby",
                sp.GetServices<IEngineCapabilityContributor>())));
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
        bool jsonMode = args.TakeWhile(a => a != "--").Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) ||
                        string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "1", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "true", StringComparison.OrdinalIgnoreCase);

        var extracted = ExtractAppDataArgs(args, hasExplicitAppDataOverride: appDataDirectory is not null);
        if (extracted.ErrorMessage is not null)
        {
            return CliResultExtensions.WriteValidationError(
                console,
                extracted.ErrorCode ?? "Cli.InvalidArgs",
                extracted.ErrorMessage,
                jsonMode);
        }

        string? effectiveDir = appDataDirectory ?? extracted.Directory;
        bool isTemp = appDataDirectory is null && extracted.IsTemp;

        if (!string.IsNullOrWhiteSpace(effectiveDir))
        {
            if (!TryValidateAppDataDirectoryPath(effectiveDir, out var validatedDir, out var pathErrCode, out var pathErrMsg))
            {
                return CliResultExtensions.WriteValidationError(
                    console,
                    pathErrCode,
                    pathErrMsg,
                    jsonMode);
            }
            effectiveDir = validatedDir;
        }

        using var provider = BuildServiceProvider(effectiveDir, isTemp);
        return await ExecuteWithProviderAsync(args, console, provider, cancellationToken);
    }

    internal static bool TryValidateAppDataDirectoryPath(
        string rawPath,
        out string fullPath,
        out string errorCode,
        out string errorMessage)
    {
        fullPath = string.Empty;
        errorCode = string.Empty;
        errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
        {
            errorCode = "Cli.InvalidPath";
            errorMessage = "App data path cannot be empty or contain null characters.";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(rawPath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorCode = "Cli.InvalidPath";
            errorMessage = $"Invalid app data path '{rawPath}': {ex.Message}";
            return false;
        }

        if (File.Exists(fullPath))
        {
            errorCode = "Cli.InvalidPath";
            errorMessage = $"App data path '{fullPath}' points to an existing file, not a directory.";
            return false;
        }

        return true;
    }

    public static Task<int> ExecuteWithProviderAsync(
        string[] args, IConsole console, IServiceProvider provider, CancellationToken cancellationToken = default)
    {
        var dispatcher = provider.GetRequiredService<CommandDispatcher>();
        return dispatcher.ExecuteAsync(args, console, cancellationToken);
    }

    private static readonly HashSet<string> KnownValueOptions =
        CommandDispatcher.BuildKnownValueOptions(CliServiceRegistration.RegisteredCommands);

    private readonly record struct ExtractedAppData(
        string? Directory,
        bool IsTemp,
        string? ErrorCode = null,
        string? ErrorMessage = null);

    private static ExtractedAppData ExtractAppDataArgs(string[] args, bool hasExplicitAppDataOverride)
    {
        string? fullOverride = null;
        string? tempOverride = null;
        bool sawFull = false;
        bool sawTemp = false;
        bool fullMissingValue = false;
        bool tempMissingValue = false;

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
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    fullOverride = args[++i];
                else
                    fullMissingValue = true;
            }
            else if (opt == "app-data-temp")
            {
                sawTemp = true;
                if (eqIdx >= 0)
                    tempOverride = rawOpt[(eqIdx + 1)..];
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    tempOverride = args[++i];
                else
                    tempMissingValue = true;
            }
            else if (eqIdx < 0 && KnownValueOptions.Contains(opt))
            {
                if (i + 1 < args.Length) i++;
            }
        }

        if (sawFull && sawTemp)
            return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Options '--app-data' and '--app-data-temp' are mutually exclusive.");
        if (fullMissingValue)
            return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Option '--app-data' requires a directory path.");
        if (tempMissingValue)
            return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Option '--app-data-temp' requires a directory path.");
        if (sawFull)
        {
            if (string.IsNullOrWhiteSpace(fullOverride))
                return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Option '--app-data' cannot be empty or whitespace.");
            return new ExtractedAppData(fullOverride, IsTemp: false);
        }
        if (sawTemp)
        {
            if (string.IsNullOrWhiteSpace(tempOverride))
                return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Option '--app-data-temp' cannot be empty or whitespace.");
            return new ExtractedAppData(tempOverride, IsTemp: true);
        }

        if (hasExplicitAppDataOverride || sawFull || sawTemp)
            return new ExtractedAppData(null, IsTemp: false);

        var envFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        var envTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        bool hasEnvFull = !string.IsNullOrWhiteSpace(envFull);
        bool hasEnvTemp = !string.IsNullOrWhiteSpace(envTemp);
        if (hasEnvFull && hasEnvTemp)
            return new ExtractedAppData(null, false, "Cli.InvalidArgs", "Environment variables 'MBY_APP_DATA' and 'MBY_APP_DATA_TEMP' are mutually exclusive. Unset one or pass '--app-data' / '--app-data-temp' explicitly.");
        if (hasEnvFull)
            return new ExtractedAppData(envFull, IsTemp: false);
        if (hasEnvTemp)
            return new ExtractedAppData(envTemp, IsTemp: true);

        return new ExtractedAppData(null, IsTemp: false);
    }
}
