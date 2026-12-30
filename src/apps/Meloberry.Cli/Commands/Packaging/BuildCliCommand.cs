using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed partial class BuildCliCommand : CliCommand
{
    private const string UsageText = "build <sessionId|session.json|-> [options]";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "verify", "static-only", "save-session", "all-themes", "single-file", "skip-invalid"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "out", "timeout", "theme", "session", "attach-source"
    };

    [GeneratedRegex(@"^Session_\d{8}_\d{6}_\d{3}$", RegexOptions.Compiled)]
    private static partial Regex StrictWorkspaceIdRegex();

    public BuildCliCommand()
        : base(new CommandDescriptor(
            Verb: "build",
            Usage: UsageText,
            Summary: "Compile a study session into a standalone interactive WebApp.",
            Description: "Validates and compiles a saved session, session.json file, or stdin ('-') into an interactive study WebApp folder or single .html file.\nReturns the output path, build counts, and optional verification results; session.json builds are temporary unless --save-session or --session is set.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            MutuallyExclusiveOptions: [new OptionExclusion("save-session", "session", "Cannot specify both '--save-session' and '--session' together.")],
            RepeatableValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "attach-source" },
            Options:
            [
                new("-o, --out <path>", "Output WebApp directory (or .html file path when --single-file is set)."),
                new("--single-file", "Compile into one self-contained portable .html file."),
                new("--all-themes", "Include all 4 themes (berry, light, dark, paper) with runtime theme switching."),
                new("--theme <name>", "Set the default theme: berry, light, dark, or paper."),
                new("--verify", "Run automated post-build verification and exit 2 if any check fails."),
                new("--static-only", "Run static HTML, script, style, and asset integrity checks without launching a browser."),
                new("--timeout <sec>", "Verification timeout in seconds (default 30, range 5..180)."),
                new("--save-session", "Save a session.json build as a new session in the library."),
                new("--session <id>", "Save a session.json build by updating an existing session ID in place."),
                new("--attach-source <file>", "Attach a source file to the saved session (repeatable; requires --save-session or --session with session.json)."),
                new("--skip-invalid", "Omit incomplete or invalid items and report skippedItems[] in the output.")
            ],
            Examples:
            [
                "mby build ./session.json -o ./study_web --all-themes --verify --json",
                "mby build Session_2026... -o ./study_web --single-file --json"
            ]))
    {
    }

    public sealed class Handler(
        ApplySpecHandler applyHandler,
        BuildWebAppHandler buildWebHandler,
        IWorkingDirectoryProvider workingDirectoryProvider,
        UploadSessionAssetHandler? uploadSessionAssetHandler = null) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var target = context.PositionalArgs[0];
            var outDir = context.GetOptionValue("out");
            if (outDir is not null && string.IsNullOrWhiteSpace(outDir))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--out' cannot be empty or whitespace.", context.GlobalOptions.Json);

            bool verify = context.HasFlag("verify");
            bool staticOnly = context.HasFlag("static-only");
            bool saveSession = context.HasFlag("save-session");
            bool allThemes = context.HasFlag("all-themes");
            bool singleFile = context.HasFlag("single-file");
            bool skipInvalid = context.HasFlag("skip-invalid");

            var themeCheck = ThemeTokens.ValidateOptionalTheme(context.GetTrimmedOptionValue("theme"));
            if (!themeCheck.IsSuccess)
                return themeCheck.ToExitCode(context.Console, context.GlobalOptions.Json);
            var themeOverride = themeCheck.Value;

            var existingSessionId = context.GetTrimmedOptionValue("session");
            var attachSources = context.GetOptionValues("attach-source");

            if (!singleFile && outDir is not null && File.Exists(Path.GetFullPath(outDir.Trim())))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidPath", $"Expected a directory path for '-o / --out', but '{outDir}' is an existing file.", context.GlobalOptions.Json);
            if (singleFile && outDir is not null && Directory.Exists(Path.GetFullPath(outDir.Trim())))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidPath", $"Expected a file path for '-o / --out' with '--single-file', but '{outDir}' is a directory.", context.GlobalOptions.Json);
            if (!CliCommandHelpers.TryParseTimeoutOption(context, out int timeout, out int? timeoutErr))
                return timeoutErr!.Value;

            bool isStdin = string.Equals(target, "-", StringComparison.Ordinal);
            bool isExistingFile = !isStdin && File.Exists(target);
            bool isExistingDir = !isStdin && !isExistingFile && Directory.Exists(target);
            bool isWorkspaceDbFolder = isExistingDir && IsWorkspaceDatabaseDirectory(target);
            bool isStrictWsId = !isStdin && !isExistingFile && StrictWorkspaceIdRegex().IsMatch(target);

            if (isStdin || isExistingFile || (isExistingDir && !isWorkspaceDbFolder))
            {
                var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, target);
                if (errExit is not null) return errExit.Value;

                bool persistSession = saveSession || !string.IsNullOrWhiteSpace(existingSessionId);
                if (attachSources.Count > 0 && !persistSession)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        "Option '--attach-source' requires '--save-session' or '--session <id>' when building from session.json.",
                        context.GlobalOptions.Json);
                }

                var effectiveBuildOut = outDir ?? Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), singleFile ? "mby_web.html" : "mby_web");
                var applyRes = await applyHandler.HandleAsync(
                    new ApplySpecCommand(
                        filePath,
                        inlineJson,
                        WorkingDirectory: null,
                        BuildOutDir: effectiveBuildOut,
                        Quiet: context.GlobalOptions.Quiet,
                        Verbose: context.GlobalOptions.Verbose,
                        VerifyWeb: verify,
                        StaticVerifyOnly: staticOnly,
                        VerifyTimeoutSeconds: timeout,
                        Ephemeral: !persistSession,
                        IncludeAllThemes: allThemes,
                        ThemeOverride: themeOverride,
                        ExistingSessionId: existingSessionId,
                        SingleFile: singleFile,
                        SkipInvalid: skipInvalid,
                        AttachSourcePaths: attachSources.Count > 0 ? attachSources : null),
                    context.CancellationToken);
                if (!applyRes.IsSuccess) return applyRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = applyRes.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.TargetId,
                        v.WebOutputPath,
                        verifyPassed = v.Verify?.Passed,
                        skippedCount = v.SkippedItems?.Count ?? 0
                    }
                    : v;
                var skippedNote = v.SkippedItems is { Count: > 0 } ? $" ({v.SkippedItems.Count} incomplete/invalid item(s) skipped)" : string.Empty;
                CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.WebOutputPath}'{skippedNote}");
                return ExitCodes.Success;
            }

            if (isStrictWsId || isWorkspaceDbFolder)
            {
                if (saveSession || !string.IsNullOrWhiteSpace(existingSessionId))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Options '--save-session' and '--session' are only supported when building from session.json or '-'.", context.GlobalOptions.Json);

                var trimmedTarget = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var effectiveWsId = isWorkspaceDbFolder
                    ? Path.GetFileName(trimmedTarget)
                    : target;
                var workspaceParentDir = isWorkspaceDbFolder
                    ? Path.GetDirectoryName(Path.GetFullPath(trimmedTarget))
                    : null;

                if (attachSources.Count > 0 && uploadSessionAssetHandler is not null)
                {
                    foreach (var attachPath in attachSources)
                    {
                        var valRes = await uploadSessionAssetHandler.ValidateAttachSourceAsync(attachPath, context.CancellationToken);
                        if (!valRes.IsSuccess) return valRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                    }
                }

                var buildRes = await buildWebHandler.HandleAsync(
                    new BuildWebAppCommand(
                        Address: effectiveWsId,
                        OutputDirectory: outDir,
                        Verify: verify,
                        Verbose: context.GlobalOptions.Verbose,
                        Quiet: context.GlobalOptions.Quiet,
                        StaticVerifyOnly: staticOnly,
                        VerifyTimeoutSeconds: timeout,
                        WorkspaceParentDirectory: workspaceParentDir,
                        IncludeAllThemes: allThemes,
                        ThemeOverride: themeOverride,
                        SingleFile: singleFile,
                        SkipInvalid: skipInvalid),
                    context.CancellationToken);
                if (!buildRes.IsSuccess) return buildRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                if (attachSources.Count > 0 && uploadSessionAssetHandler is not null)
                {
                    foreach (var attachPath in attachSources)
                    {
                        var upRes = await uploadSessionAssetHandler.HandleAsync(
                            new UploadSessionAssetCommand(effectiveWsId, attachPath, Role: "source"),
                            context.CancellationToken);
                        if (!upRes.IsSuccess) return upRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                    }
                }

                var v = buildRes.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.TargetId,
                        v.IndexHtmlPath,
                        v.SingleFile,
                        verifyPassed = v.Verify?.Passed,
                        skippedCount = v.SkippedItems?.Count ?? 0
                    }
                    : v;
                var skippedNote = v.SkippedItems is { Count: > 0 } ? $" ({v.SkippedItems.Count} incomplete/invalid item(s) skipped)" : string.Empty;
                CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.IndexHtmlPath}'{skippedNote}");
                return ExitCodes.Success;
            }

            return Result.Failure(new Error(
                "Json.FileNotFound",
                $"Input file or directory '{target}' was not found.",
                ErrorType.NotFound,
                Hint: "Pass an existing spec file/directory, '-' for stdin, or a valid Session_* ID.")).ToExitCode(context.Console, context.GlobalOptions.Json);
        }

        private static bool IsWorkspaceDatabaseDirectory(string path)
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return !string.IsNullOrWhiteSpace(name) && File.Exists(Path.Combine(trimmed, $"{name}.db"));
        }
    }
}
