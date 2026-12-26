using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed partial class BuildCliCommand : CliCommand
{
    private const string UsageText = "build <wsId|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--save-session] [--all-themes] [--sync-draft] [--timeout 30] [--preview] [--no-wait]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "preview", "no-wait", "verify", "static-only", "save-session", "all-themes", "single-file", "sync-draft" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "out", "timeout" };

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
            Prerequisites: "Workspace ID must already exist in CWD or LocalAppData, or pass a canonical session.json file / '-' for one-shot compile (ephemeral by default; pass --save-session to persist into LocalAppData).",
            OptionsHelp:
            [
                "-o, --out <path>     Output WebApp directory (or .html path when --single-file is set).",
                "--single-file        Compile into a single portable self-contained .html file (inlines CSS, JS, KaTeX, and base64 images).",
                "--verify             Run automated runtime verification after building (exits 2 on failure).",
                "--static-only        Run static HTML/JS/CSS/asset integrity verification without launching a browser.",
                "--save-session       For one-shot builds, persist the compiled session into LocalAppData instead of using an ephemeral workspace.",
                "--all-themes         Emit all 4 CSS themes (berry, light, dark, paper) and the postMessage theme override bridge.",
                "--sync-draft         Sync .meloberry/draft.json from the built source/workspace.",
                "--timeout <sec>      Headless browser verification timeout in seconds (default 30, range 5..180).",
                "--preview            Serve built WebApp locally.",
                "--no-wait            Exit immediately after printing preview URL (useful with --preview)."
            ],
            Examples:
            [
                "mby build ./session.json -o ./study_web --verify --json",
                "mby build ./session.json -o ./study_web --save-session --all-themes --json",
                "mby build Session_2026... -o ./study_web --json"
            ]))
    {
    }

    public sealed class Handler(
        ApplySpecHandler applyHandler,
        BuildWebAppHandler buildWebHandler,
        ILocalPreviewHost previewHost,
        IWorkingDirectoryProvider workingDirectoryProvider,
        IWorkspaceRepository? workspaceRepository = null,
        SyncDraftFromSourceHandler? syncDraftHandler = null) : ICommandHandler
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
            bool syncDraft = context.HasFlag("sync-draft");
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
                        Ephemeral: !saveSession,
                        IncludeAllThemes: allThemes,
                        SyncDraft: syncDraft,
                        SingleFile: singleFile),
                    context.CancellationToken);
                if (!applyRes.IsSuccess) return applyRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = applyRes.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.TargetId,
                        v.WebOutputPath,
                        verifyPassed = v.Verify?.Passed
                    }
                    : v;
                previewTarget = singleFile
                    ? v.WebOutputPath!
                    : Path.GetDirectoryName(v.WebOutputPath!)!;
                previewExtraMetadata = payload;
                if (!preview)
                {
                    CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.WebOutputPath}'");
                    return ExitCodes.Success;
                }
            }
            else if (isStrictWsId || isWorkspaceDbFolder)
            {
                if (saveSession)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--save-session' is only supported for one-shot spec/file/dir/'-' builds.", context.GlobalOptions.Json);

                var trimmedTarget = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var effectiveWsId = isWorkspaceDbFolder
                    ? Path.GetFileName(trimmedTarget)
                    : target;
                var workspaceParentDir = isWorkspaceDbFolder
                    ? Path.GetDirectoryName(Path.GetFullPath(trimmedTarget))
                    : null;
                var buildRes = await buildWebHandler.HandleAsync(
                    new BuildWebAppCommand(effectiveWsId, outDir, verify, context.GlobalOptions.Verbose, context.GlobalOptions.Quiet, staticOnly, timeout, workspaceParentDir, allThemes, SingleFile: singleFile),
                    context.CancellationToken);
                if (!buildRes.IsSuccess) return buildRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                if (syncDraft && syncDraftHandler is not null)
                {
                    string syncWorkspaceDir = isWorkspaceDbFolder
                        ? Path.GetFullPath(trimmedTarget)
                        : (workspaceRepository is not null
                            ? (await workspaceRepository.GetCatalogEntryAsync(effectiveWsId, context.CancellationToken))?.StorageDirectory
                            : null) ?? workingDirectoryProvider.GetCurrentDirectory();

                    var syncRes = await syncDraftHandler.HandleAsync(
                        new SyncDraftFromSourceCommand(
                            Target: effectiveWsId,
                            WorkspacePath: syncWorkspaceDir),
                        context.CancellationToken);
                    if (!syncRes.IsSuccess) return syncRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                }

                var v = buildRes.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.TargetId,
                        v.IndexHtmlPath,
                        v.SingleFile,
                        verifyPassed = v.Verify?.Passed
                    }
                    : v;
                previewTarget = v.SingleFile ? v.IndexHtmlPath : v.OutputDirectory;
                previewExtraMetadata = payload;
                if (!preview)
                {
                    CliCommandHelpers.WriteOutput(context, payload, $"Built WebApp at '{v.IndexHtmlPath}'");
                    return ExitCodes.Success;
                }
            }
            else
            {
                return Result.Failure(new Error(
                    "Json.FileNotFound",
                    $"Input file or directory '{target}' was not found.",
                    ErrorType.NotFound,
                    Hint: "Pass an existing spec file/directory, '-' for stdin, or a valid workspace ID (Session_YYYYMMDD_HHMMSS_fff)."))
                    .ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            return await previewHost.ServeDirectoryAsync(previewTarget, context.Console, noWait, context.GlobalOptions.Json, context.GlobalOptions.Quiet, context.CancellationToken, previewExtraMetadata);
        }

        private static bool IsWorkspaceDatabaseDirectory(string directoryPath)
        {
            var trimmed = directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var dirName = Path.GetFileName(trimmed);
            return !string.IsNullOrWhiteSpace(dirName) &&
                   dirName.StartsWith("Session_", StringComparison.Ordinal) &&
                   File.Exists(Path.Combine(trimmed, $"{dirName}.db"));
        }
    }
}
