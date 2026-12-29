using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Cli.Parsing;

public sealed class CommandDispatcher(
    IEnumerable<CliCommand> commands,
    IServiceScopeFactory scopeFactory)
{
    private static readonly string[] GlobalValueOptions = ["app-data", "app-data-temp", "out"];
    private static readonly string[] GlobalFlagOptions = ["json", "quiet", "verbose", "help", "version"];
    private static readonly HashSet<string> GlobalFlagOptionSet = new(GlobalFlagOptions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> EmptyOptionSet = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, CliCommand> _commands =
        commands.ToDictionary(c => c.Descriptor.Verb, StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _knownValueOptions = BuildKnownOptions(commands, c => c.Descriptor.AllowedValueOptions, s => s.AllowedValueOptions, GlobalValueOptions);
    private readonly HashSet<string> _knownFlagOptions = BuildKnownOptions(commands, c => c.Descriptor.AllowedFlagOptions, s => s.AllowedFlagOptions, GlobalFlagOptions);

    internal static HashSet<string> BuildKnownValueOptions(IEnumerable<CliCommand> commands) =>
        BuildKnownOptions(commands, c => c.Descriptor.AllowedValueOptions, s => s.AllowedValueOptions, GlobalValueOptions);

    private static HashSet<string> BuildKnownOptions(
        IEnumerable<CliCommand> commands,
        Func<CliCommand, IReadOnlySet<string>?> selector,
        Func<SubcommandHelp, IReadOnlySet<string>?> subSelector,
        string[] globals)
    {
        var set = new HashSet<string>(globals, StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in commands)
        {
            var opts = selector(cmd);
            if (opts is not null)
                set.UnionWith(opts);
            if (cmd.Descriptor.Subcommands is not null)
            {
                foreach (var sub in cmd.Descriptor.Subcommands.Values)
                {
                    var subOpts = subSelector(sub);
                    if (subOpts is not null)
                        set.UnionWith(subOpts);
                }
            }
        }
        return set;
    }

    public async Task<int> ExecuteAsync(
        string[] args,
        IConsole console,
        CancellationToken cancellationToken = default)
    {
        bool envAgent = string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "1", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Environment.GetEnvironmentVariable("MBY_AGENT"), "true", StringComparison.OrdinalIgnoreCase);

        bool jsonMode = envAgent || args.TakeWhile(a => a != "--").Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase));

        try
        {
            if (!TryParseArgs(args, envAgent, out var verb, out var positional, out var named, out var globals, out var showHelp, out var showVersion, out var parseErrCode, out var parseErr))
            {
                return CliResultExtensions.WriteValidationError(console, parseErrCode ?? "Cli.ParseError", parseErr!, jsonMode);
            }

            jsonMode = globals.Json;

            if (showVersion && (showHelp || string.Equals(verb, "help", StringComparison.OrdinalIgnoreCase)))
            {
                return CliResultExtensions.WriteValidationError(
                    console,
                    "Cli.InvalidArgs",
                    "Options '--version' and '--help' are mutually exclusive.",
                    globals.Json);
            }

            if (showVersion)
            {
                var versionPositional = new List<string>();
                if (!string.IsNullOrWhiteSpace(verb) && !string.Equals(verb, "version", StringComparison.OrdinalIgnoreCase))
                    versionPositional.Add(verb);
                versionPositional.AddRange(positional);

                var versionCommand = _commands["version"];
                if (TryValidateCommandOptions(versionCommand, versionPositional, named, console, globals.Json, out var verOptExit))
                    return verOptExit;
                return await InvokeCommandAsync(versionCommand, console, globals, versionPositional, named, cancellationToken);
            }

            if (string.Equals(verb, "help", StringComparison.OrdinalIgnoreCase))
            {
                if (named.Count > 0)
                    return CliResultExtensions.WriteValidationError(console, "Cli.UnsupportedOption", $"Unknown option '--{named.Keys.First()}' for 'help'.", globals.Json);
                if (positional.Count == 0)
                {
                    WriteGlobalHelp(_commands.Values, console, globals.Json);
                    return ExitCodes.Success;
                }

                if (!_commands.TryGetValue(positional[0], out var helpTarget))
                {
                    return CliResultExtensions.WriteValidationError(
                        console,
                        "Cli.UnknownCommand",
                        $"Unknown command '{positional[0]}'. Run 'mby help' for supported commands.",
                        globals.Json);
                }

                if (positional.Count >= 2)
                {
                    var subTokens = positional.Skip(1).ToList();
                    if (helpTarget.Descriptor.Subcommands is null)
                    {
                        return CliResultExtensions.WriteValidationError(
                            console,
                            "Cli.InvalidArgs",
                            $"Command '{helpTarget.Descriptor.Verb}' has no subcommands; unexpected argument '{subTokens[0]}'.",
                            globals.Json);
                    }

                    var key = ResolveSubcommandKey(helpTarget.Descriptor.Subcommands, subTokens);
                    if (key is null)
                    {
                        return CliResultExtensions.WriteValidationError(
                            console,
                            "Cli.UnknownCommand",
                            $"Unknown subcommand '{subTokens[0]}' for '{helpTarget.Descriptor.Verb}'. Run 'mby help {helpTarget.Descriptor.Verb}' for supported subcommands.",
                            globals.Json);
                    }

                    int keyTokenCount = key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    if (subTokens.Count > keyTokenCount)
                    {
                        if (keyTokenCount == 1 && HasNestedSubcommands(helpTarget.Descriptor.Subcommands, key))
                        {
                            return CliResultExtensions.WriteValidationError(
                                console,
                                "Cli.UnknownCommand",
                                $"Unknown subcommand '{subTokens[0]} {subTokens[1]}' for '{helpTarget.Descriptor.Verb}'. Run 'mby help {helpTarget.Descriptor.Verb}' for supported subcommands.",
                                globals.Json);
                        }

                        return CliResultExtensions.WriteValidationError(
                            console,
                            "Cli.InvalidArgs",
                            $"Unexpected extra argument '{subTokens[keyTokenCount]}' for 'mby help {helpTarget.Descriptor.Verb} {key}'.",
                            globals.Json);
                    }

                    TryWriteSubcommandHelp(helpTarget, key, console, globals.Json);
                    return ExitCodes.Success;
                }

                WriteCommandHelp(helpTarget, console, globals.Json, globals.Verbose);
                return ExitCodes.Success;
            }

            if (string.IsNullOrWhiteSpace(verb))
            {
                if (named.Count > 0)
                    return CliResultExtensions.WriteValidationError(console, "Cli.UnsupportedOption", $"Option '--{named.Keys.First()}' requires a command.", globals.Json);
                WriteGlobalHelp(_commands.Values, console, globals.Json);
                return ExitCodes.Success;
            }

            if (!_commands.TryGetValue(verb, out var cliCommand))
            {
                return CliResultExtensions.WriteValidationError(
                    console,
                    "Cli.UnknownCommand",
                    $"Unknown command '{verb}'. Run 'mby help' for supported commands.",
                    globals.Json);
            }

            if (showHelp)
            {
                if (positional.Count >= 1 && cliCommand.Descriptor.Subcommands is not null)
                {
                    var key = ResolveSubcommandKey(cliCommand.Descriptor.Subcommands, positional);
                    if (key is null)
                    {
                        return CliResultExtensions.WriteValidationError(
                            console,
                            "Cli.UnknownCommand",
                            $"Unknown subcommand '{positional[0]}' for '{cliCommand.Descriptor.Verb}'. Run 'mby help {cliCommand.Descriptor.Verb}' for supported subcommands.",
                            globals.Json);
                    }

                    int keyTokenCount = key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    if (keyTokenCount == 1 && positional.Count >= 2 && HasNestedSubcommands(cliCommand.Descriptor.Subcommands, key))
                    {
                        return CliResultExtensions.WriteValidationError(
                            console,
                            "Cli.UnknownCommand",
                            $"Unknown subcommand '{positional[0]} {positional[1]}' for '{cliCommand.Descriptor.Verb}'. Run 'mby help {cliCommand.Descriptor.Verb}' for supported subcommands.",
                            globals.Json);
                    }

                    if (TryWriteSubcommandHelp(cliCommand, key, console, globals.Json))
                        return ExitCodes.Success;
                }
                WriteCommandHelp(cliCommand, console, globals.Json, globals.Verbose);
                return ExitCodes.Success;
            }

            if (TryValidateCommandOptions(cliCommand, positional, named, console, globals.Json, out var cmdOptExit))
                return cmdOptExit;

            return await InvokeCommandAsync(cliCommand, console, globals, positional, named, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CliResultExtensions.WriteFailureError(console, "Cli.Cancelled", "Operation was cancelled.", jsonMode);
        }
        catch (StorageCorruptionException ex)
        {
            return CliResultExtensions.WriteFailureError(console, ex.ErrorCode, ex.Message, jsonMode, hint: ex.Hint);
        }
        catch (Exception ex)
        {
            return CliResultExtensions.WriteFailureError(console, "Cli.UnexpectedError", ex.Message, jsonMode);
        }
    }

    private sealed record EffectiveCommandScope(
        IReadOnlySet<string> Flags,
        IReadOnlySet<string> Values,
        string ScopeLabel,
        string Usage,
        int SubcommandTokenCount,
        int? MinArgs,
        int? MaxArgs,
        IReadOnlySet<string> AllowEmptyValues,
        IReadOnlyList<OptionExclusion>? Exclusions,
        IReadOnlyList<OptionRequirement>? Requirements,
        IReadOnlySet<string> RepeatableValues);

    private static EffectiveCommandScope ResolveEffectiveScope(
        CliCommand cliCommand,
        IReadOnlyList<string> positional)
    {
        var desc = cliCommand.Descriptor;
        if (positional.Count >= 1 && desc.Subcommands is not null)
        {
            var subKey = ResolveSubcommandKey(desc.Subcommands, positional);
            if (subKey is not null && desc.Subcommands.TryGetValue(subKey, out var subHelp))
            {
                int keyTokens = subKey.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                bool hasScopedOpts = subHelp.AllowedFlagOptions is not null || subHelp.AllowedValueOptions is not null;
                return new EffectiveCommandScope(
                    Flags: hasScopedOpts ? (subHelp.AllowedFlagOptions ?? EmptyOptionSet) : (desc.AllowedFlagOptions ?? EmptyOptionSet),
                    Values: hasScopedOpts ? (subHelp.AllowedValueOptions ?? EmptyOptionSet) : (desc.AllowedValueOptions ?? EmptyOptionSet),
                    ScopeLabel: $"{desc.Verb} {subKey}",
                    Usage: subHelp.Usage,
                    SubcommandTokenCount: keyTokens,
                    MinArgs: subHelp.MinArgs,
                    MaxArgs: subHelp.MaxArgs,
                    AllowEmptyValues: subHelp.AllowEmptyValueOptions ?? desc.AllowEmptyValueOptions ?? EmptyOptionSet,
                    Exclusions: subHelp.MutuallyExclusiveOptions ?? desc.MutuallyExclusiveOptions,
                    Requirements: subHelp.RequiredWithOptions ?? desc.RequiredWithOptions,
                    RepeatableValues: subHelp.RepeatableValueOptions ?? desc.RepeatableValueOptions ?? EmptyOptionSet);
            }
        }

        return new EffectiveCommandScope(
            Flags: desc.AllowedFlagOptions ?? EmptyOptionSet,
            Values: desc.AllowedValueOptions ?? EmptyOptionSet,
            ScopeLabel: desc.Verb,
            Usage: desc.Usage,
            SubcommandTokenCount: 0,
            MinArgs: desc.MinArgs,
            MaxArgs: desc.MaxArgs,
            AllowEmptyValues: desc.AllowEmptyValueOptions ?? EmptyOptionSet,
            Exclusions: desc.MutuallyExclusiveOptions,
            Requirements: desc.RequiredWithOptions,
            RepeatableValues: desc.RepeatableValueOptions ?? EmptyOptionSet);
    }

    private static (IReadOnlySet<string> Flags, IReadOnlySet<string> Values, string ScopeLabel) ResolveEffectiveOptionSets(
        CliCommand cliCommand,
        IReadOnlyList<string> positional)
    {
        var scope = ResolveEffectiveScope(cliCommand, positional);
        return (scope.Flags, scope.Values, scope.ScopeLabel);
    }

    private static bool TryValidateCommandOptions(
        CliCommand cliCommand,
        IReadOnlyList<string> positional,
        IReadOnlyDictionary<string, List<string>> named,
        IConsole console,
        bool json,
        out int exitCode)
    {
        var scope = ResolveEffectiveScope(cliCommand, positional);

        foreach (var (optName, values) in named)
        {
            bool isFlag = values.Count == 0;
            bool supported = isFlag
                ? scope.Flags.Contains(optName)
                : scope.Values.Contains(optName);

            if (!supported)
            {
                exitCode = CliResultExtensions.WriteValidationError(
                    console,
                    "Cli.UnsupportedOption",
                    $"Option '--{optName}' is not supported by command '{scope.ScopeLabel}'.",
                    json);
                return true;
            }

            if (!isFlag && values.Count > 1 && !scope.RepeatableValues.Contains(optName))
            {
                exitCode = CliResultExtensions.WriteValidationError(
                    console,
                    "Cli.InvalidArgs",
                    $"Option '--{optName}' cannot be specified multiple times.",
                    json);
                return true;
            }

            if (!isFlag && !scope.AllowEmptyValues.Contains(optName) && values.Any(string.IsNullOrWhiteSpace))
            {
                exitCode = CliResultExtensions.WriteValidationError(
                    console,
                    "Cli.InvalidArgs",
                    $"Option '--{optName}' cannot be empty or whitespace.",
                    json);
                return true;
            }

            if (!isFlag && string.Equals(optName, "out", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var outVal in values)
                {
                    var pathCheck = PathSafetyValidator.ValidatePathSyntax(outVal, "-o / --out");
                    if (!pathCheck.IsSuccess)
                    {
                        exitCode = Result.Failure(pathCheck.Error!).ToExitCode(console, json);
                        return true;
                    }
                }
            }
        }

        if (scope.Exclusions is { Count: > 0 })
        {
            foreach (var ex in scope.Exclusions)
            {
                if (named.ContainsKey(ex.OptionA) && named.ContainsKey(ex.OptionB))
                {
                    exitCode = CliResultExtensions.WriteValidationError(
                        console,
                        "Cli.InvalidArgs",
                        ex.Message ?? $"Cannot specify both '--{ex.OptionA}' and '--{ex.OptionB}' together.",
                        json);
                    return true;
                }
            }
        }

        if (scope.Requirements is { Count: > 0 })
        {
            foreach (var req in scope.Requirements)
            {
                if (named.ContainsKey(req.Option) && !named.ContainsKey(req.RequiresOption))
                {
                    exitCode = CliResultExtensions.WriteValidationError(
                        console,
                        "Cli.InvalidArgs",
                        req.Message ?? $"Option '--{req.Option}' requires '--{req.RequiresOption}'.",
                        json);
                    return true;
                }
            }
        }

        int argCount = positional.Count - scope.SubcommandTokenCount;
        if ((scope.MinArgs.HasValue && argCount < scope.MinArgs.Value) ||
            (scope.MaxArgs.HasValue && argCount > scope.MaxArgs.Value))
        {
            exitCode = CliResultExtensions.WriteValidationError(
                console,
                "Cli.InvalidArgs",
                $"Usage: mby {scope.Usage}",
                json);
            return true;
        }

        exitCode = ExitCodes.Success;
        return false;
    }

    private static void WriteGlobalHelp(IEnumerable<CliCommand> commands, IConsole console, bool json)
    {
        var list = commands.ToList();
        if (json)
        {
            var payload = new
            {
                usage = "mby <command> [args] [options]",
                commands = list.Select(c => new
                {
                    verb = c.Descriptor.Verb,
                    usage = c.Descriptor.Usage,
                    description = c.Descriptor.Description
                }).ToList()
            };
            console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data = payload }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull));
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("mby <command> [args] [options]");
        sb.AppendLine();
        sb.AppendLine("Global flags: --json | --app-data <dir> | --app-data-temp <dir> | --quiet | --verbose | -h, --help | -v, --version");
        sb.AppendLine();
        sb.AppendLine($"Cmds ({list.Count}):");
        foreach (var cmd in list)
            sb.AppendLine($"  {cmd.Descriptor.Usage}");
        sb.AppendLine();
        sb.AppendLine("Run 'mby help <command>' or 'mby <command> --help' for command details.");
        console.Out.WriteLine(sb.ToString().TrimEnd());
    }

    private static string? ResolveSubcommandKey(IReadOnlyDictionary<string, SubcommandHelp> subcommands, IReadOnlyList<string> positional)
    {
        if (positional.Count >= 2)
        {
            var twoPart = $"{positional[0]} {positional[1]}";
            var match2 = subcommands.Keys.FirstOrDefault(k => string.Equals(k, twoPart, StringComparison.OrdinalIgnoreCase));
            if (match2 is not null) return match2;
        }
        return subcommands.Keys.FirstOrDefault(k => string.Equals(k, positional[0], StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasNestedSubcommands(IReadOnlyDictionary<string, SubcommandHelp> subcommands, string parentKey)
    {
        var prefix = parentKey + " ";
        return subcommands.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryWriteSubcommandHelp(CliCommand command, string subcommand, IConsole console, bool json)
    {
        var subs = command.Descriptor.Subcommands;
        if (subs is null) return false;
        var entry = subs.FirstOrDefault(kv => string.Equals(kv.Key, subcommand, StringComparison.OrdinalIgnoreCase));
        if (entry.Key is null) return false;

        var s = entry.Value;
        if (json)
        {
            var payload = new
            {
                verb = command.Descriptor.Verb,
                subcommand = entry.Key,
                usage = s.Usage,
                description = s.Description,
                options = s.OptionsHelp,
                examples = s.Examples
            };
            console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data = payload }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull));
            return true;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"mby {s.Usage}");
        sb.AppendLine();
        sb.AppendLine(s.Description);
        if (s.OptionsHelp is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Options:");
            foreach (var opt in s.OptionsHelp)
                sb.AppendLine($"  {opt}");
        }
        if (s.Examples is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Examples:");
            foreach (var ex in s.Examples)
                sb.AppendLine($"  {ex}");
        }
        console.Out.WriteLine(sb.ToString().TrimEnd());
        return true;
    }

    private static void WriteCommandHelp(CliCommand command, IConsole console, bool json, bool verbose)
    {
        var d = command.Descriptor;
        if (json)
        {
            if (d.Subcommands is { Count: > 0 } && !verbose)
            {
                var compactPayload = new
                {
                    verb = d.Verb,
                    usage = d.Usage,
                    description = d.Description,
                    prerequisites = d.Prerequisites,
                    subcommands = d.Subcommands
                        .Where(kv => !kv.Key.Contains(' '))
                        .Select(kv => new
                        {
                            name = kv.Key,
                            usage = kv.Value.Usage,
                            description = kv.Value.Description
                        }).ToList(),
                    hint = $"Run 'mby {d.Verb} <subcommand> --help --json' for subcommand options, or pass '--verbose' for all options."
                };
                console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data = compactPayload }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull));
                return;
            }

            var payload = new
            {
                verb = d.Verb,
                usage = d.Usage,
                description = d.Description,
                prerequisites = d.Prerequisites,
                subcommands = d.Subcommands?.Select(kv => new
                {
                    name = kv.Key,
                    usage = kv.Value.Usage,
                    description = kv.Value.Description
                }).ToList(),
                options = d.OptionsHelp,
                examples = d.Examples
            };
            console.Out.WriteLine(JsonSerializer.Serialize(new { success = true, data = payload }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull));
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"mby {d.Usage}");
        sb.AppendLine();
        sb.AppendLine(d.Description);
        if (!string.IsNullOrWhiteSpace(d.Prerequisites))
        {
            sb.AppendLine();
            sb.AppendLine("Prerequisites:");
            sb.AppendLine($"  {d.Prerequisites}");
        }
        if (d.Subcommands is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Subcommands:");
            foreach (var (name, sub) in d.Subcommands)
                sb.AppendLine($"  {name,-18} {sub.Description}");
            sb.AppendLine();
            sb.AppendLine($"Run 'mby {d.Verb} <subcommand> --help' for subcommand options and examples.");
        }
        if (d.OptionsHelp is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Options:");
            foreach (var opt in d.OptionsHelp)
                sb.AppendLine($"  {opt}");
        }
        if (d.Examples is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Examples:");
            foreach (var ex in d.Examples)
                sb.AppendLine($"  {ex}");
        }
        console.Out.WriteLine(sb.ToString().TrimEnd());
    }

    private async Task<int> InvokeCommandAsync(
        CliCommand cliCommand,
        IConsole console,
        GlobalCliOptions globals,
        IReadOnlyList<string> positional,
        IReadOnlyDictionary<string, List<string>> named,
        CancellationToken cancellationToken)
    {
        ServiceProvider? overrideProvider = null;
        IServiceScopeFactory activeFactory = scopeFactory;
        try
        {
            if (!string.IsNullOrWhiteSpace(globals.AppDataDirectory))
            {
                if (!CliApplicationRunner.TryValidateAppDataDirectoryPath(globals.AppDataDirectory, out var requestedFull, out var pathErrCode, out var pathErrMsg))
                    return CliResultExtensions.WriteValidationError(console, pathErrCode, pathErrMsg, globals.Json);

                string? activeFull = null;
                using (var checkScope = scopeFactory.CreateScope())
                {
                    var activeStorage = checkScope.ServiceProvider.GetService<IStoragePathProvider>();
                    if (!string.IsNullOrWhiteSpace(activeStorage?.AppDataDirectory))
                        activeFull = Path.GetFullPath(activeStorage.AppDataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                if (!string.Equals(requestedFull, activeFull, StringComparison.OrdinalIgnoreCase))
                {
                    overrideProvider = CliApplicationRunner.BuildServiceProvider(requestedFull, isTempAppData: globals.IsTempAppData);
                    activeFactory = overrideProvider.GetRequiredService<IServiceScopeFactory>();
                }
            }

            using var scope = activeFactory.CreateScope();
            var handler = (ICommandHandler)scope.ServiceProvider.GetRequiredService(cliCommand.Descriptor.HandlerType);
            return await handler.InvokeAsync(new CliInvocationContext(console, globals, positional, named, cancellationToken));
        }
        finally
        {
            overrideProvider?.Dispose();
        }
    }

    private (IReadOnlySet<string> Flags, IReadOnlySet<string> Values, string? ScopeLabel) PreScanCommandOptionSets(string[] args)
    {
        string? verb = null;
        var leadingSubTokens = new List<string>(2);
        CliCommand? matchedCmd = null;
        IReadOnlySet<string> scanValues = _knownValueOptions;

        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token == "--") break;

            if (token is "-v" or "-h") continue;
            if (token == "-o")
            {
                if (i + 1 < args.Length && !IsOptionLikeToken(args[i + 1])) i++;
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                int eqIdx = token.IndexOf('=', 2);
                if (eqIdx > 2) continue;
                var opt = token[2..].ToLowerInvariant();
                if (opt is "json" or "quiet" or "verbose" or "help" or "version") continue;
                if (opt is "app-data" or "app-data-temp" || scanValues.Contains(opt))
                {
                    if (i + 1 < args.Length && !IsOptionLikeToken(args[i + 1])) i++;
                }
                continue;
            }

            if (token.Length > 1 && token[0] == '-' && !LooksLikeNegativeNumber(token))
                continue;

            if (verb is null)
            {
                verb = token;
                if (_commands.TryGetValue(verb, out matchedCmd))
                {
                    var cmdVals = new HashSet<string>(["app-data", "app-data-temp", "out"], StringComparer.OrdinalIgnoreCase);
                    if (matchedCmd.Descriptor.AllowedValueOptions is not null)
                        cmdVals.UnionWith(matchedCmd.Descriptor.AllowedValueOptions);
                    if (matchedCmd.Descriptor.Subcommands is not null)
                    {
                        foreach (var sub in matchedCmd.Descriptor.Subcommands.Values)
                        {
                            if (sub.AllowedValueOptions is not null)
                                cmdVals.UnionWith(sub.AllowedValueOptions);
                        }
                    }
                    scanValues = cmdVals;
                }
            }
            else if (leadingSubTokens.Count < 2)
            {
                leadingSubTokens.Add(token);
            }
        }

        if (matchedCmd is not null)
        {
            var (flags, values, scope) = ResolveEffectiveOptionSets(matchedCmd, leadingSubTokens);
            return (flags, values, scope);
        }

        return (_knownFlagOptions, _knownValueOptions, null);
    }

    private bool TryParseArgs(
        string[] args,
        bool envAgent,
        out string verb,
        out List<string> positional,
        out Dictionary<string, List<string>> named,
        out GlobalCliOptions globals,
        out bool showPrime,
        out bool showVersion,
        out string? errorCode,
        out string? errorMessage)
    {
        verb = string.Empty;
        positional = [];
        named = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        showPrime = false;
        showVersion = false;
        errorCode = null;
        errorMessage = null;

        var (scopedFlags, scopedValues, scopeLabel) = PreScanCommandOptionSets(args);

        bool json = envAgent;
        string? appDataDir = null;
        string? appDataTempDir = null;
        bool sawAppData = false;
        bool sawAppDataTemp = false;
        bool quiet = false;
        bool verbose = false;
        bool endOfOptions = false;
        var rawPositionals = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (!endOfOptions && token == "--")
            {
                if (rawPositionals.Count == 0)
                {
                    globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                    errorCode = "Cli.InvalidArgs";
                    errorMessage = "Unexpected '--' before command name.";
                    return false;
                }
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && token == "-v")
            {
                showVersion = true;
                continue;
            }

            if (!endOfOptions && token == "-h")
            {
                showPrime = true;
                continue;
            }

            if (!endOfOptions && token == "-o")
            {
                if (i + 1 >= args.Length || IsOptionLikeToken(args[i + 1]))
                {
                    globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                    errorCode = "Cli.ParseError";
                    errorMessage = "Option '-o' requires a path.";
                    return false;
                }
                AddNamedValue(named, "out", args[++i]);
                continue;
            }

            if (!endOfOptions && token.StartsWith("--", StringComparison.Ordinal))
            {
                int eqIdx = token.IndexOf('=', 2);
                if (eqIdx > 2)
                {
                    var eqOpt = token[2..eqIdx].ToLowerInvariant();
                    var inlineVal = token[(eqIdx + 1)..];
                    if (eqOpt == "app-data")
                    {
                        sawAppData = true;
                        appDataDir = inlineVal;
                    }
                    else if (eqOpt == "app-data-temp")
                    {
                        sawAppDataTemp = true;
                        appDataTempDir = inlineVal;
                    }
                    else if (GlobalFlagOptionSet.Contains(eqOpt))
                    {
                        globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                        errorCode = "Cli.ParseError";
                        errorMessage = $"Flag '--{eqOpt}' does not accept a value.";
                        return false;
                    }
                    else if (scopedValues.Contains(eqOpt))
                    {
                        AddNamedValue(named, eqOpt, inlineVal);
                    }
                    else if (scopedFlags.Contains(eqOpt))
                    {
                        globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                        errorCode = "Cli.ParseError";
                        errorMessage = $"Flag '--{eqOpt}' does not accept a value.";
                        return false;
                    }
                    else if (_knownValueOptions.Contains(eqOpt) || _knownFlagOptions.Contains(eqOpt))
                    {
                        globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                        errorCode = "Cli.UnsupportedOption";
                        errorMessage = scopeLabel is not null
                            ? $"Option '--{eqOpt}' is not supported by command '{scopeLabel}'."
                            : $"Option '--{eqOpt}' is not supported.";
                        return false;
                    }
                    else
                    {
                        globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                        errorCode = "Cli.ParseError";
                        errorMessage = $"Unknown option '--{eqOpt}'.";
                        return false;
                    }
                    continue;
                }

                var opt = token[2..].ToLowerInvariant();
                switch (opt)
                {
                    case "json":
                        json = true;
                        break;
                    case "quiet":
                        quiet = true;
                        break;
                    case "verbose":
                        verbose = true;
                        break;
                    case "help":
                        showPrime = true;
                        break;
                    case "version":
                        showVersion = true;
                        break;
                    case "app-data":
                        if (i + 1 >= args.Length || IsOptionLikeToken(args[i + 1]))
                        {
                            globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                            errorCode = "Cli.InvalidArgs";
                            errorMessage = "Option '--app-data' requires a directory path.";
                            return false;
                        }
                        sawAppData = true;
                        appDataDir = args[++i];
                        break;
                    case "app-data-temp":
                        if (i + 1 >= args.Length || IsOptionLikeToken(args[i + 1]))
                        {
                            globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                            errorCode = "Cli.InvalidArgs";
                            errorMessage = "Option '--app-data-temp' requires a directory path.";
                            return false;
                        }
                        sawAppDataTemp = true;
                        appDataTempDir = args[++i];
                        break;
                    default:
                        if (scopedFlags.Contains(opt))
                        {
                            if (!named.ContainsKey(opt)) named[opt] = [];
                        }
                        else if (scopedValues.Contains(opt))
                        {
                            if (i + 1 >= args.Length || IsOptionLikeToken(args[i + 1]))
                            {
                                globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                                errorCode = "Cli.ParseError";
                                errorMessage = $"Option '--{opt}' requires a value.";
                                return false;
                            }
                            AddNamedValue(named, opt, args[++i]);
                        }
                        else if (_knownFlagOptions.Contains(opt) || _knownValueOptions.Contains(opt))
                        {
                            globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                            errorCode = "Cli.UnsupportedOption";
                            errorMessage = scopeLabel is not null
                                ? $"Option '--{opt}' is not supported by command '{scopeLabel}'."
                                : $"Option '--{opt}' is not supported.";
                            return false;
                        }
                        else
                        {
                            globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                            errorCode = "Cli.ParseError";
                            errorMessage = $"Unknown option '--{opt}'.";
                            return false;
                        }
                        break;
                }
            }
            else if (!endOfOptions && token.Length > 1 && token[0] == '-' && !LooksLikeNegativeNumber(token))
            {
                globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, appDataDir is null && appDataTempDir is not null);
                errorCode = "Cli.ParseError";
                errorMessage = $"Unknown option '{token}'.";
                return false;
            }
            else
            {
                rawPositionals.Add(token);
            }
        }

        if (sawAppData && sawAppDataTemp)
        {
            globals = new GlobalCliOptions(json, appDataDir, quiet, verbose, IsTempAppData: false);
            errorCode = "Cli.InvalidArgs";
            errorMessage = "Options '--app-data' and '--app-data-temp' are mutually exclusive.";
            return false;
        }

        if (sawAppData && string.IsNullOrWhiteSpace(appDataDir))
        {
            globals = new GlobalCliOptions(json, null, quiet, verbose, IsTempAppData: false);
            errorCode = "Cli.InvalidArgs";
            errorMessage = "Option '--app-data' cannot be empty or whitespace.";
            return false;
        }

        if (sawAppDataTemp && string.IsNullOrWhiteSpace(appDataTempDir))
        {
            globals = new GlobalCliOptions(json, null, quiet, verbose, IsTempAppData: false);
            errorCode = "Cli.InvalidArgs";
            errorMessage = "Option '--app-data-temp' cannot be empty or whitespace.";
            return false;
        }

        if (quiet && verbose)
        {
            globals = new GlobalCliOptions(json, appDataDir ?? appDataTempDir, quiet, verbose, IsTempAppData: appDataDir is null && !string.IsNullOrWhiteSpace(appDataTempDir));
            errorCode = "Cli.InvalidArgs";
            errorMessage = "Options '--quiet' and '--verbose' are mutually exclusive.";
            return false;
        }

        globals = new GlobalCliOptions(
            json,
            appDataDir ?? appDataTempDir,
            quiet,
            verbose,
            IsTempAppData: appDataDir is null && !string.IsNullOrWhiteSpace(appDataTempDir));
        if (rawPositionals.Count == 0)
            return true;

        if (string.IsNullOrWhiteSpace(rawPositionals[0]))
        {
            errorCode = "Cli.InvalidArgs";
            errorMessage = "Command name cannot be empty or whitespace. Run 'mby help' for supported commands.";
            return false;
        }

        verb = rawPositionals[0];
        positional.AddRange(rawPositionals.Skip(1));
        return true;
    }

    private static bool IsOptionLikeToken(string token) =>
        token == "--" ||
        token.StartsWith("--", StringComparison.Ordinal) ||
        token is "-h" or "-v" or "-o";

    private static bool LooksLikeNegativeNumber(string token) =>
        token.Length > 1 &&
        token[0] == '-' &&
        (char.IsAsciiDigit(token[1]) || (token[1] == '.' && token.Length > 2 && char.IsAsciiDigit(token[2]))) &&
        double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);

    private static void AddNamedValue(Dictionary<string, List<string>> named, string key, string value)
    {
        if (!named.TryGetValue(key, out var list))
        {
            list = [];
            named[key] = list;
        }
        list.Add(value);
    }
}
