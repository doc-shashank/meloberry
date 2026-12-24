using System.Text.RegularExpressions;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Cli.Commands;

public sealed partial class BuildCliCommand : CliCommand
{
    private const string UsageText = "build <wsId|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--ephemeral] [--all-themes] [--sync-draft] [--no-signal] [--signal-dir dir] [--timeout 30] [--preview] [--no-wait]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "preview", "no-wait", "verify", "static-only", "ephemeral", "all-themes", "single-file", "no-signal", "sync-draft" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "out", "timeout", "signal-dir" };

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
            Prerequisites: "Workspace ID must already exist in CWD or .meloberry/workspaces, or pass a canonical session.json file / '-' for one-shot compile (persists workspace DB under .meloberry/workspaces unless --ephemeral is passed).",
            OptionsHelp:
            [
                "-o, --out <path>     Output WebApp directory (or .html path when --single-file is set).",
                "--single-file        Compile into a single portable self-contained .html file (inlines CSS, JS, KaTeX, and base64 images).",
                "--verify             Run automated runtime verification after building (exits 2 on failure).",
                "--static-only        Check static HTML/JS/CSS/asset integrity without launching a browser.",
                "--ephemeral          For one-shot builds, compile inside a temporary workspace and delete it afterwards.",
                "--all-themes         Emit all 4 CSS themes (berry, light, dark, paper) and the postMessage theme override bridge.",
                "--sync-draft         Sync .meloberry/draft.json from the built source/workspace.",
                "--no-signal          Suppress .meloberry/events.jsonl event emission.",
                "--signal-dir <dir>   Target directory for .meloberry/events.jsonl.",
                "--timeout <sec>      Headless browser verification timeout in seconds (default 30, range 5..180).",
                "--preview            Serve built WebApp locally.",
                "--no-wait            Exit immediately after printing preview URL (useful with --preview)."
            ],
            Examples:
            [
                "mby build ./session.json -o ./study_web --verify --json",
                "mby build ./session.json -o ./study_web --ephemeral --all-themes --json",
                "mby build Session_2026... -o ./study_web --json"
            ]))
    {
    }

    public sealed class Handler(
        ApplySpecHandler applyHandler,
        BuildWebAppHandler buildWebHandler,
        ILocalPreviewHost previewHost,
        IWorkingDirectoryProvider workingDirectoryProvider,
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
            bool ephemeral = context.HasFlag("ephemeral");
            bool allThemes = context.HasFlag("all-themes") || true;
            bool singleFile = context.HasFlag("single-file");
            bool syncDraft = context.HasFlag("sync-draft");
            var (emitSignal, suppressSignal, signalDir) = CliCommandHelpers.ResolveSignalOptions(context);
            if (!CliCommandHelpers.TryParseTimeoutOption(context, out int timeout, out int? timeoutErr))
                return timeoutErr!.Value;

            bool isStdin = string.Equals(target, "-", StringComparison.Ordinal);
            bool isExistingFile = !isStdin && File.Exists(target);
            bool isExistingDir = !isStdin && !isExistingFile && Directory.Exists(target);
            bool isWorkspaceDbFolder = isExistingDir && IsWorkspaceDatabaseDirectory(target);
            bool isStrictWsId = !isStdin && !isExistingFile && StrictWorkspaceIdRegex().IsMatch(target);

            string webOutDir;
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
                        Ephemeral: ephemeral,
                        IncludeAllThemes: allThemes,
                        EmitSignal: emitSignal,
                        SignalDirectory: signalDir,
                        SyncDraft: syncDraft,
                        SuppressSignal: suppressSignal,
                        SingleFile: singleFile),
                    context.CancellationToken);
                if (!applyRes.IsSuccess) return applyRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                webOutDir = Path.GetDirectoryName(applyRes.Value.WebOutputPath!)!;
                if (!preview)
                {
                    CliCommandHelpers.WriteOutput(context, applyRes.Value, $"Built WebApp at '{applyRes.Value.WebOutputPath}'");
                    return ExitCodes.Success;
                }
            }
            else if (isStrictWsId || isWorkspaceDbFolder)
            {
                if (ephemeral)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--ephemeral' is only supported for one-shot spec/file/dir/'-' builds.", context.GlobalOptions.Json);

                var trimmedTarget = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var effectiveWsId = isWorkspaceDbFolder
                    ? Path.GetFileName(trimmedTarget)
                    : target;
                var workspaceParentDir = isWorkspaceDbFolder
                    ? Path.GetDirectoryName(Path.GetFullPath(trimmedTarget))
                    : null;
                var buildRes = await buildWebHandler.HandleAsync(
                    new BuildWebAppCommand(effectiveWsId, outDir, verify, context.GlobalOptions.Verbose, context.GlobalOptions.Quiet, staticOnly, timeout, workspaceParentDir, allThemes, emitSignal, signalDir, SuppressSignal: suppressSignal, SingleFile: singleFile),
                    context.CancellationToken);
                if (!buildRes.IsSuccess) return buildRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                if (syncDraft && syncDraftHandler is not null)
                {
                    var syncRes = await syncDraftHandler.HandleAsync(
                        new SyncDraftFromSourceCommand(
                            Target: effectiveWsId,
                            WorkspacePath: workingDirectoryProvider.GetCurrentDirectory(),
                            EmitSignal: emitSignal,
                            SignalDirectory: signalDir,
                            Source: "build",
                            SuppressSignal: suppressSignal),
                        context.CancellationToken);
                    if (!syncRes.IsSuccess) return syncRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                }

                webOutDir = buildRes.Value.OutputDirectory;
                if (!preview)
                {
                    CliCommandHelpers.WriteOutput(context, buildRes.Value, $"Built WebApp at '{buildRes.Value.IndexHtmlPath}'");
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

            return await previewHost.ServeDirectoryAsync(webOutDir, context.Console, noWait, context.GlobalOptions.Json, context.GlobalOptions.Quiet, context.CancellationToken);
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

public sealed class PkgCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "include-layout", "copy", "overwrite" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "out", "title", "description", "platform" };

    public PkgCliCommand()
        : base(new CommandDescriptor(
            Verb: "pkg",
            Usage: "pkg <export <wsId> <desktop|android> [outPath] [--include-layout] | export-course <wsId...> [--title t] [--description d] [--platform desktop|android] [-o outPath] [--include-layout] | inspect <file.mbypkg> | import <file.mbypkg> [destDir] [--copy|--overwrite]>",
            Description: "Exports single-session or multi-session Course Pack .mbypkg v0 archives (SHA-256 verified), inspects packages without touching the database, or imports with conflict handling.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Runs mandatory lint before export; default export writes <id>.mbypkg into the workspace's project root (for .meloberry/workspaces) or parent directory unless an output path is given. Import defaults to safe rejection on conflict unless --copy or --overwrite is passed.",
            OptionsHelp:
            [
                "--include-layout     Bundle non-default global layout profiles & entity layoutOverrides inside the .mbypkg.",
                "--copy               On import conflict, allocate fresh session ID(s) and rewrite internal cross-session links.",
                "--overwrite          On import conflict, atomically replace existing session(s) in place with rollback safety.",
                "-o, --out <path>     Output .mbypkg file path or directory (for export-course).",
                "--title <text>       Course pack display title (for export-course).",
                "--description <text> Course pack description (for export-course).",
                "--platform <p>       Target platform for export-course: 'desktop' (default) or 'android'."
            ],
            Examples:
            [
                "mby pkg export Session_2026... android ./chapter2.mbypkg --json",
                "mby pkg export-course Session_A Session_B --title \"Cardiology\" -o ./cardiology.mbypkg --json",
                "mby pkg inspect ./chapter2.mbypkg --json",
                "mby pkg import ./chapter2.mbypkg ./.meloberry/workspaces --copy --json"
            ]))
    {
    }

    public sealed class Handler(
        ExportPackageHandler exportHandler,
        ExportCoursePackHandler exportCourseHandler,
        InspectPackageHandler inspectHandler,
        ImportPackageHandler importHandler) : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg <export|export-course|inspect|import> ...", context.GlobalOptions.Json));

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (sub == "export")
            {
                if (context.PositionalArgs.Count is < 3 or > 4)
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg export <wsId> <desktop|android> [outPath] [--include-layout]", context.GlobalOptions.Json));

                var wsId = context.PositionalArgs[1];
                var platform = context.PositionalArgs[2];
                var outPath = context.PositionalArgs.Count == 4 ? context.PositionalArgs[3] : context.GetOptionValue("out");
                bool includeLayout = context.HasFlag("include-layout");

                return CliCommandHelpers.FinishAsync(
                    context,
                    exportHandler.HandleAsync(new ExportPackageCommand(wsId, outPath, platform, includeLayout), context.CancellationToken),
                    v => $"Exported {v.TargetPlatform} package to '{v.PackagePath}'");
            }

            if (sub == "export-course")
            {
                if (context.PositionalArgs.Count < 2)
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg export-course <wsId1> [wsId2...] [--title \"Course\"] [--description \"...\"] [--platform desktop|android] [-o outPath] [--include-layout]", context.GlobalOptions.Json));

                var sessionIds = context.PositionalArgs.Skip(1).ToList();
                var title = context.GetOptionValue("title");
                var description = context.GetOptionValue("description");
                var platform = context.GetOptionValue("platform") ?? "desktop";
                var outPath = context.GetOptionValue("out");
                bool includeLayout = context.HasFlag("include-layout");

                return CliCommandHelpers.FinishAsync(
                    context,
                    exportCourseHandler.HandleAsync(new ExportCoursePackCommand(sessionIds, title, description, outPath, platform, includeLayout), context.CancellationToken),
                    v => $"Exported course pack '{v.Title}' ({v.SessionIds.Count} session(s)) to '{v.PackagePath}'");
            }

            if (sub == "inspect")
            {
                if (context.PositionalArgs.Count != 2)
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg inspect <mbypkgPath>", context.GlobalOptions.Json));

                var pkgPath = context.PositionalArgs[1];
                return CliCommandHelpers.FinishAsync(
                    context,
                    inspectHandler.HandleAsync(new InspectPackageQuery(pkgPath, IncludeCoverThumbnail: false, CheckConflicts: true), context.CancellationToken),
                    v => $"{v.Preview.Title} [{v.Kind}] | sessions={v.Preview.SessionCount}, articles={v.Preview.ArticleCount}, questions={v.Preview.QuestionCount}, assets={v.Preview.AssetCount} | integrity={v.IntegrityStatus}");
            }

            if (sub == "import")
            {
                if (context.PositionalArgs.Count is < 2 or > 3)
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg import <mbypkgPath> [destDir] [--copy | --overwrite]", context.GlobalOptions.Json));

                bool useCopy = context.HasFlag("copy");
                bool useOverwrite = context.HasFlag("overwrite");
                if (useCopy && useOverwrite)
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Options '--copy' and '--overwrite' are mutually exclusive.", context.GlobalOptions.Json));

                var policy = useCopy
                    ? PackageConflictPolicy.Copy
                    : useOverwrite
                        ? PackageConflictPolicy.Overwrite
                        : PackageConflictPolicy.Fail;

                var pkgPath = context.PositionalArgs[1];
                var destDir = context.PositionalArgs.Count == 3 ? context.PositionalArgs[2] : null;
                return CliCommandHelpers.FinishAsync(
                    context,
                    importHandler.HandleAsync(new ImportPackageCommand(pkgPath, destDir, policy), context.CancellationToken),
                    v => v.Kind == "course" && v.Sessions is { Count: > 1 }
                        ? $"Imported course pack {v.PackageId} ({v.Sessions.Count} sessions) into '{Path.GetDirectoryName(v.StorageDirectory)}'"
                        : $"Imported {v.Kind} {v.ImportedId} into '{v.StorageDirectory}'");
            }

            return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown pkg subcommand '{sub}'. Use 'export', 'export-course', 'inspect', or 'import'.", context.GlobalOptions.Json));
        }
    }
}

public sealed class LayoutCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "no-wait" };

    public LayoutCliCommand()
        : base(new CommandDescriptor(
            Verb: "layout",
            Usage: "layout <get [target] | set <target> <prop> <val> | reset [target] [prop...] | edit [target] [--no-wait]>",
            Description: "Reads layout bounds, updates or resets 'global', base ('article', 'mcq', 'flashcard'), or per-spec (19 content specs) profile properties, or launches the local GUI layout editor.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            Prerequisites: "Layout profiles persist in <app-data>/app_settings.db. Deck-global settings ('themeMode', 'slideTransitionMs') live on the 'global' target. Tier-1 base profiles ('article', 'mcq', 'flashcard') provide defaults inherited by Tier-2 per-spec profiles ('text'..'case').",
            OptionsHelp:
            [
                "--no-wait   Exit immediately after printing the local GUI editor URL (used with 'layout edit')."
            ],
            Examples:
            [
                "mby layout get mcq --json",
                "mby layout set article blockSpacingPx 24 --json",
                "mby layout reset mcq optionColumns --json",
                "mby layout edit fill-blank --no-wait --json"
            ]))
    {
    }

    public sealed class Handler(
        GetLayoutBoundsHandler boundsHandler,
        SetLayoutPropertyHandler setHandler,
        ResetLayoutProfileHandler resetHandler,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout <get|set|reset|edit> ...", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (!string.Equals(sub, "edit", StringComparison.Ordinal) && context.HasFlag("no-wait"))
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.UnsupportedOption",
                    $"Option '--no-wait' is not supported by 'layout {sub}'. Use '--no-wait' only with 'layout edit'.",
                    context.GlobalOptions.Json);

            if (sub == "get")
            {
                if (context.PositionalArgs.Count > 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout get [<target>]", context.GlobalOptions.Json);

                var targetType = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null;
                var boundsRes = await boundsHandler.HandleAsync(new GetLayoutBoundsQuery(targetType), context.CancellationToken);
                if (!boundsRes.IsSuccess)
                    return boundsRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var allProps = boundsRes.Value.Properties;
                if (targetType is null && !context.GlobalOptions.Verbose)
                {
                    var overrides = allProps
                        .Where(p => !string.Equals(p.CurrentValue, p.DefaultValue, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    var summaryText = overrides.Count == 0
                        ? $"All {LayoutBoundsCatalog.AllValidTargets.Count} layout targets are at default values. Pass '<target>' (e.g. 'mby layout get mcq') or '--verbose' to list all defaults."
                        : string.Join(
                            Environment.NewLine,
                            overrides.Select(p =>
                                $"{p.TargetType,-9} | {p.Property,-20} | current={p.CurrentValue,-10} | bounds=[{p.AllowedBounds}] (default={p.DefaultValue})"));
                    var compactPayload = new
                    {
                        mode = "overrides",
                        overrideCount = overrides.Count,
                        totalTargets = LayoutBoundsCatalog.AllValidTargets.Count,
                        hint = "Pass '<target>' (e.g. 'mby layout get mcq --json') or '--verbose' for all defaults.",
                        properties = overrides
                    };
                    CliCommandHelpers.WriteOutput(context, compactPayload, summaryText);
                    return ExitCodes.Success;
                }

                CliCommandHelpers.WriteOutput(
                    context,
                    boundsRes.Value,
                    string.Join(
                        Environment.NewLine,
                        allProps.Select(p =>
                            $"{p.TargetType,-9} | {p.Property,-20} | current={p.CurrentValue,-10} | bounds=[{p.AllowedBounds}] (default={p.DefaultValue})")));
                return ExitCodes.Success;
            }

            if (sub == "set")
            {
                if (context.PositionalArgs.Count != 4)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout set <target> <property> <value>", context.GlobalOptions.Json);

                return await CliCommandHelpers.FinishAsync(
                    context,
                    setHandler.HandleAsync(new SetLayoutPropertyCommand(context.PositionalArgs[1], context.PositionalArgs[2], context.PositionalArgs[3]), context.CancellationToken),
                    v => $"Updated {v.TargetIdOrType}.{v.Property} = {v.NormalizedValue}");
            }

            if (sub == "reset")
            {
                if (context.PositionalArgs.Count == 1)
                {
                    var targets = Meloberry.Domain.Layouts.LayoutBoundsCatalog.AllValidTargets;
                    var resetTargets = new List<string>(targets.Count);
                    foreach (var target in targets)
                    {
                        var res = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(target), context.CancellationToken);
                        if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                        resetTargets.Add(res.Value.TargetType);
                    }
                    CliCommandHelpers.WriteOutput(
                        context,
                        new { reset = true, targets = resetTargets, keys = (IReadOnlyList<string>?)null },
                        $"Reset all layout profiles ({string.Join(", ", resetTargets)}) to defaults.");
                    return ExitCodes.Success;
                }

                var resetTarget = context.PositionalArgs[1];
                IReadOnlyList<string>? resetKeys = context.PositionalArgs.Count > 2
                    ? context.PositionalArgs.Skip(2).ToList()
                    : null;
                var singleRes = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(resetTarget, resetKeys), context.CancellationToken);
                if (!singleRes.IsSuccess) return singleRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var summary = resetKeys is { Count: > 0 }
                    ? $"Reset {singleRes.Value.TargetType} properties ({string.Join(", ", resetKeys)}) to defaults."
                    : $"Reset {singleRes.Value.TargetType} layout profile to defaults.";
                CliCommandHelpers.WriteOutput(
                    context,
                    new { reset = true, targets = new[] { singleRes.Value.TargetType }, keys = resetKeys },
                    summary);
                return ExitCodes.Success;
            }

            if (sub == "edit")
            {
                if (context.PositionalArgs.Count > 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout edit [target] [--no-wait]", context.GlobalOptions.Json);

                var targetType = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : "text";
                return await previewHost.ServeLayoutEditorAsync(targetType, context.Console, context.HasFlag("no-wait"), context.GlobalOptions.Json, silent: context.GlobalOptions.Quiet, context.CancellationToken);
            }

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown layout subcommand '{sub}'. Use 'get', 'set', 'reset', or 'edit'.", context.GlobalOptions.Json);
        }
    }
}

public sealed class AnalyzeCliCommand : CliCommand
{
    private const string UsageText = "analyze <webDir|report.json> [--headless] [--static-only] [--timeout 30] [--all] [--live] [--ingest file|-] [--no-wait]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "all", "live", "no-wait", "headless", "static-only" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "timeout", "ingest" };

    public AnalyzeCliCommand()
        : base(new CommandDescriptor(
            Verb: "analyze",
            Usage: UsageText,
            Description: "Runs zero-touch headless browser/static verification (--headless/--static-only), ingests external telemetry JSON (--ingest), or analyzes captured *.analysis.json telemetry reports.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "For --headless: Edge or Chrome installed (or MBY_BROWSER_PATH set). For --ingest: pass <webDir> and JSON file or '-'. For telemetry mode: requires reports/*.analysis.json.",
            OptionsHelp:
            [
                "--headless       Launch headless Edge/Chrome via CDP, step every slide/question, check images/overflow/KaTeX/console, write reports/verify.latest.json.",
                "--static-only    Verify HTML/JS/CSS, DATA JSON, and referenced local image assets on disk without launching a browser.",
                "--timeout <n>    Timeout in seconds for --headless (default 30, range 5..180).",
                "--ingest <f|->   Validate and store an analysis telemetry report JSON into <webDir>/reports/.",
                "--live           Start preview server + /api/analysis receiver to save runtime session telemetry.",
                "--all            Aggregate all saved *.analysis.json telemetry files in <webDir>/reports.",
                "--no-wait        Exit immediately after printing URL in --live mode."
            ],
            Examples:
            [
                "mby analyze ./study_web --headless --json",
                "mby analyze ./study_web --static-only --json",
                "mby analyze ./study_web --ingest - --json",
                "mby analyze ./study_web --all --no-wait --json"
            ]))
    {
    }

    public sealed class Handler(
        AnalyzeWebAppHandler useCase,
        VerifyWebAppHandler verifyUseCase,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var targetPath = context.PositionalArgs[0];
            var ingestTarget = context.GetOptionValue("ingest");
            if (!string.IsNullOrWhiteSpace(ingestTarget))
            {
                var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, ingestTarget);
                if (errExit is not null) return errExit.Value;

                return await CliCommandHelpers.FinishAsync(
                    context,
                    useCase.IngestAsync(new IngestAnalysisCommand(targetPath, filePath, inlineJson), context.CancellationToken),
                    saved => $"Saved analysis report '{saved.JsonPath}' and summary '{saved.MarkdownPath}'.");
            }

            bool headless = context.HasFlag("headless");
            bool staticOnly = context.HasFlag("static-only");

            if (headless || staticOnly)
            {
                if (!CliCommandHelpers.TryParseTimeoutOption(context, out int timeout, out int? timeoutErr))
                    return timeoutErr!.Value;

                var verRes = await verifyUseCase.HandleAsync(new VerifyWebAppCommand(targetPath, staticOnly, timeout), context.CancellationToken);
                if (!verRes.IsSuccess) return verRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var report = verRes.Value;
                var summary = $"Verify {(report.Passed ? "PASSED" : "FAILED")} ({report.Engine}): slides={report.SlidesChecked}, images={report.ImagesChecked}, consoleErrors={report.ConsoleErrors.Count}, brokenAssets={report.BrokenAssets.Count}, overflow={report.OverflowIssues.Count}, katexErrors={report.KatexErrors.Count}";

                if (!report.Passed)
                {
                    if (context.GlobalOptions.Json)
                    {
                        return Result.Failure(new Error(
                            "Verify.Failed",
                            summary,
                            ErrorType.Validation,
                            Hint: string.IsNullOrWhiteSpace(report.ReportPath) ? null : $"Inspect verification details at '{report.ReportPath}'.",
                            Data: report)).ToExitCode(context.Console, json: true);
                    }
                    context.Console.Error.WriteLine(summary);
                    return ExitCodes.ValidationError;
                }

                CliCommandHelpers.WriteOutput(context, report, summary);
                return ExitCodes.Success;
            }

            if (context.HasFlag("live"))
                return await previewHost.ServeForLiveAnalysisAsync(targetPath, context.Console, context.HasFlag("no-wait"), context.GlobalOptions.Json, context.GlobalOptions.Quiet, context.CancellationToken);

            return await CliCommandHelpers.FinishAsync(
                context,
                useCase.HandleAsync(new AnalyzeWebAppQuery(targetPath, context.HasFlag("all")), context.CancellationToken),
                v => v.MarkdownSummary);
        }
    }
}
