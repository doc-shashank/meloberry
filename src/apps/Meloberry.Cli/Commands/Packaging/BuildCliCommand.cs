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
    private const string UsageText =
        "build <sessionId|session.json|-> [-o webDir|out.html] [--single-file] [--all-themes] [--theme <t>] [--verify] [--static-only] [--timeout 30] [--save-session] [--session <id>] [--attach-source <file>...] [--skip-invalid] [--preview] [--no-wait]";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "preview", "no-wait", "verify", "static-only", "save-session", "all-themes", "single-file", "skip-invalid"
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
            Description: "Runs mandatory lint and emits the deterministic study WebApp from a Session_* workspace or canonical session.json (or stdin).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Pass a managed Session_* ID, a canonical session.json file, or '-' (stdin). One-shot session.json builds are ephemeral unless --save-session or --session <id> is specified.",
            OptionsHelp:
            [
                "-o, --out <path>       Output WebApp directory (or .html path when --single-file is set).",
                "--single-file          Compile into a single portable self-contained .html file (inlines CSS, JS, KaTeX, and base64 images).",
                "--all-themes           Emit all 4 CSS themes (berry, light, dark, paper) and the postMessage theme override bridge.",
                "--theme <name>         Override default CSS theme: berry, light, dark, or paper.",
                "--verify               Run automated runtime verification after building (exits 2 on failure).",
                "--static-only          Run static HTML/JS/CSS/asset integrity verification without launching a browser.",
                "--timeout <sec>        Headless browser verification timeout in seconds (default 30, range 5..180).",
                "--save-session         For one-shot session.json builds, persist the compiled session into LocalAppData.",
                "--session <id>         For session.json builds, update an existing managed session in place.",
                "--attach-source <file> Attach source file(s) to the Vault for the target session (repeatable).",
                "--skip-invalid         Opt-in partial build: omit incomplete/lint-failing items and report skippedItems[].",
                "--preview              Serve built WebApp locally.",
                "--no-wait              Exit immediately after printing preview URL (useful with --preview)."
            ],
            Examples:
            [
                "mby build ./session.json -o ./study_web --verify --json",
                "mby build ./session.json --session Session_2026... -o ./study_web --all-themes --verify --json",
                "mby build Session_2026... -o ./study_web --skip-invalid --json"
            ]))
    {
    }

    public sealed class Handler(
        ApplySpecHandler applyHandler,
        BuildWebAppHandler buildWebHandler,
        ILocalPreviewHost previewHost,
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

            bool preview = context.HasFlag("preview");
            bool noWait = context.HasFlag("no-wait");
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

            string previewTarget;
            object? previewExtraMetadata;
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
                previewTarget = singleFile
                    ? v.WebOutputPath!
                    : Path.GetDirectoryName(v.WebOutputPath!)!;
                previewExtraMetadata = payload;
                if (!preview)
                {
                    var skippedNote = v.SkippedItems is { Count: > 0 } ? $" ({v.SkippedItems.Count} incomplete/invalid item(s) skipped)" : string.Empty;
                    CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.WebOutputPath}'{skippedNote}");
                    return ExitCodes.Success;
                }
            }
            else if (isStrictWsId || isWorkspaceDbFolder)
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
                previewTarget = v.SingleFile ? v.IndexHtmlPath : v.OutputDirectory;
                previewExtraMetadata = payload;
                if (!preview)
                {
                    var skippedNote = v.SkippedItems is { Count: > 0 } ? $" ({v.SkippedItems.Count} incomplete/invalid item(s) skipped)" : string.Empty;
                    CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.IndexHtmlPath}'{skippedNote}");
                    return ExitCodes.Success;
                }
            }
            else
            {
                return Result.Failure(new Error(
                    "Json.FileNotFound",
                    $"Input file or directory '{target}' was not found.",
                    ErrorType.NotFound,
                    Hint: "Pass an existing spec file/directory, '-' for stdin, or a valid Session_* ID.")).ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            return await previewHost.ServeDirectoryAsync(
                previewTarget,
                context.Console,
                noWait,
                context.GlobalOptions.Json,
                silent: context.GlobalOptions.Quiet,
                cancellationToken: context.CancellationToken,
                extraMetadata: previewExtraMetadata);
        }

        private static bool IsWorkspaceDatabaseDirectory(string path)
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return !string.IsNullOrWhiteSpace(name) && File.Exists(Path.Combine(trimmed, $"{name}.db"));
        }
    }
}
