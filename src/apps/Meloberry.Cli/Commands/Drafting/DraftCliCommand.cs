using System.Text;
using System.Text.Json;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class DraftCliCommand : CliCommand
{
    private const string UsageText = "draft <get|replace|patch|comp|spec|batch|sync|finalize> [args...] [--workspace dir] [--no-signal]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "placeholders", "all-themes", "single-file", "verify", "static-only", "no-signal", "clear", "dry-run", "include-layout", "no-validate"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "session", "view", "title", "desc", "mode",
        "use-pdf", "allow-placeholders", "source-text", "subtype", "qty", "notes", "modes",
        "data", "body-file", "source", "out", "out-parent", "timeout", "signal-dir",
        "export-target", "package-out", "target-platform", "theme"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["get"] = new(
                "draft get [--view outline|full] [--workspace dir] [--session id]",
                "Reads the active workspace draft (outline by default; omits inline data blobs).",
                OptionsHelp:
                [
                    "--view <outline|full>  Output detail: 'outline' (default) or 'full'.",
                    "--workspace <dir>      Target workspace directory.",
                    "--session <id>         Target managed session ID."
                ],
                Examples: ["mby draft get --workspace ./my_ws --json", "mby draft get --view full --json"]),
            ["replace"] = new(
                "draft replace <file|-> [--workspace dir] [--session id] [--no-signal]",
                "Replaces the workspace draft from a draft JSON file or stdin ('-').",
                Examples: ["mby draft replace ./draft.json --workspace ./my_ws --json"]),
            ["patch"] = new(
                "draft patch [--title s] [--desc s] [--mode direct|liveAgent] [--use-pdf bool] [--allow-placeholders bool] [--source-text s] [--workspace dir]",
                "Patches top-level draft metadata fields.",
                OptionsHelp:
                [
                    "--title / --desc <text>      Draft title or description (pass \"\" to clear).",
                    "--mode <direct|liveAgent>    Workflow mode.",
                    "--use-pdf <true|false>       Toggle PDF extraction guidance.",
                    "--allow-placeholders <bool>  Persist allowPlaceholdersOnFinalize.",
                    "--source-text <text>         Update or clear (\"\") inline draft source notes."
                ],
                Examples: ["mby draft patch --title \"Cardiac Cycle\" --mode liveAgent --json"]),
            ["comp"] = new(
                "draft comp <add|rename|rm|move> [args...] [--workspace dir]",
                "Adds, renames, removes, or reorders (0-based index) article/quiz components.",
                OptionsHelp: ["--title <text>  Component title for 'add' or 'rename'."],
                Examples: ["mby draft comp add quiz --title \"Review Quiz\" --json", "mby draft comp move q1 0 --json"]),
            ["spec"] = new(
                "draft spec <add|update|rm|move|clone|move-to|set-content> [args...] [--workspace dir]",
                "Adds, updates, removes, clones, reorders (0-based), or sets content on specs.",
                OptionsHelp:
                [
                    "--qty <1..50>          Quantity for 'spec add' (default 1).",
                    "--subtype <str>        Spec subtype on 'spec add'/'update'.",
                    "--modes <csv>          Comma-separated modes on 'spec add'/'update'.",
                    "--notes <str>          Topic notes on 'spec add'/'update'.",
                    "--data <json|->        Structured spec JSON object or '-' (stdin).",
                    "--body-file <relPath>  Workspace-confined plain Markdown file (.md/.markdown).",
                    "--clear                Clear content back to None on 'set-content'."
                ],
                Examples:
                [
                    "mby draft spec add a1 callout --data '{\"tone\":\"clinical\",\"text\":\"**Pearl:** ...\"}' --json",
                    "mby draft spec set-content a1 text_1 --body-file content/01_intro.md --json"
                ]),
            ["batch"] = new(
                "draft batch <plan.json|-> [--workspace dir] [--session id] [--no-validate] [--no-signal]",
                "Atomically applies a sequence of draft mutations from a JSON array or {\"steps\":[...]} plan.",
                OptionsHelp:
                [
                    "--no-validate    Skip post-batch content validation (readiness still reports issues).",
                    "--workspace <d>  Target workspace directory.",
                    "--session <id>   Target managed session ID.",
                    "--no-signal      Suppress .meloberry/events.jsonl signal emission."
                ],
                Examples: ["mby draft batch ./plan.json --workspace ./my_ws --json", "mby draft batch - --workspace ./my_ws --json"]),
            ["sync"] = new(
                "draft sync <session.json|wsId> [--dry-run] [--workspace dir] [--session id] [--no-signal]",
                "Validates and syncs canonical session.json (or persisted workspace ID) into the active draft.",
                OptionsHelp: ["--dry-run  Validate in memory without saving or emitting signals."],
                Examples: ["mby draft sync ./session.json --dry-run --workspace ./my_ws --json"]),
            ["finalize"] = new(
                "draft finalize [--workspace dir] [--session id] [--placeholders] [-o webDir] [--out-parent dir] [--export-target webApp|mbypkg|both] [--package-out path] [--target-platform desktop|android] [--include-layout] [--theme name] [--all-themes] [--single-file] [--verify] [--static-only] [--timeout 30]",
                "Compiles and validates the workspace draft into a WebApp, portable .mbypkg v0 archive, or both.",
                OptionsHelp:
                [
                    "--placeholders                Allow placeholder content during finalization.",
                    "-o, --out <webDir>            Explicit WebApp output directory (or .html with --single-file).",
                    "--out-parent <dir>            Parent directory for '<slug>_web' / '<slug>.mbypkg'.",
                    "--export-target <target>      'webApp' (default), 'mbypkg', or 'both'.",
                    "--package-out <path>          Explicit .mbypkg output path.",
                    "--target-platform <platform>  'desktop' (default) or 'android'.",
                    "--include-layout              Bundle non-default layout profiles inside .mbypkg.",
                    "--theme <name>                Default theme ('berry', 'light', 'dark', or 'paper').",
                    "--all-themes                  Emit all 4 CSS themes and postMessage bridge.",
                    "--single-file                 Compile a single portable self-contained .html file.",
                    "--verify / --static-only      Verify built WebApp (--timeout 5..180)."
                ],
                Examples: ["mby draft finalize --workspace ./my_ws --all-themes --verify --static-only --json"])
        };

    public DraftCliCommand()
        : base(new CommandDescriptor(
            Verb: "draft",
            Usage: UsageText,
            Description: "Manages the workspace study draft (.meloberry/draft.json) and atomically finalizes it into a compiled WebApp.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Subcommands: 'get [--view outline|full]', 'replace <file|->', 'patch [opts]', 'comp <add|rename|rm|move>', 'spec <add|update|rm|move|clone|move-to|set-content>', 'batch <plan.json|->', 'sync <session.json|wsId> [--dry-run]', 'finalize'. Indices are 0-based. Pass '--verbose' for full inline draft payloads.",
            OptionsHelp:
            [
                "--session <id>                Target managed LocalAppData session ID (auto-detected from .meloberry-session if present).",
                "--workspace <dir>             Target workspace directory (defaults to CWD or .meloberry-session pointer).",
                "--view <outline|full>         Output detail on 'draft get': 'outline' (default, omits inline data blobs) or 'full'.",
                "--title / --desc <text>       Draft/component title or description (pass \"\" to clear).",
                "--mode <mode>                 Workflow mode: 'direct' or 'liveAgent'.",
                "--use-pdf <true|false>        Enable or disable native PDF figure extraction guidance.",
                "--allow-placeholders <bool>   Persist allowPlaceholdersOnFinalize on 'draft patch'.",
                "--source-text <text>          Update or clear (\"\") inline draft source notes.",
                "--qty <1..50>                 Quantity for 'draft spec add' (default 1).",
                "--subtype <str>               Spec subtype on 'spec add'/'update' (pass \"\" to clear).",
                "--modes <csv>                 Comma-separated modes on 'spec add'/'update' (pass \"\" to clear).",
                "--notes <str>                 Topic notes on 'spec add'/'update' (pass \"\" to clear).",
                "--data <json|->               Structured spec JSON object (or '-' to read stdin) on 'spec add'/'set-content'.",
                "--body-file <relPath>         Workspace-confined plain Markdown file (.md/.markdown) for text/callout/table/link/diff.",
                "--clear                       Clear content back to None on 'draft spec set-content'.",
                "--no-validate                 Skip content validation gate during 'draft batch'.",
                "--placeholders                Allow placeholders during 'draft finalize'.",
                "-o, --out <webDir>            Explicit WebApp output directory on 'draft finalize'.",
                "--out-parent <dir>            Parent directory for '<slug>_web' / '<slug>.mbypkg' output on 'draft finalize'.",
                "--export-target <target>      Output target on 'draft finalize': 'webApp' (default), 'mbypkg', or 'both'.",
                "--package-out <path>          Explicit .mbypkg output path on 'draft finalize' (for 'mbypkg' or 'both').",
                "--target-platform <platform>  Package platform on 'draft finalize': 'desktop' (default) or 'android'.",
                "--include-layout              Bundle non-default layouts inside exported .mbypkg on 'draft finalize'.",
                "--theme <theme>               Override default WebApp theme ('berry', 'light', 'dark', or 'paper') on 'draft finalize'.",
                "--all-themes                  Emit all 4 CSS themes and postMessage bridge on 'draft finalize'.",
                "--single-file                 Compile a single portable self-contained .html file on 'draft finalize'.",
                "--verify / --static-only      Verify built WebApp on 'draft finalize' (--timeout 5..180).",
                "--no-signal                   Suppress automatic .meloberry/events.jsonl signal emission.",
                "--dry-run                     Validate 'draft sync' (session.json) in memory without saving or emitting signals.",
                "--signal-dir <dir>            Override directory for .meloberry/events.jsonl.",
                "--source <label>              Optional producer source tag for draft_updated signals."
            ],
            Examples:
            [
                "mby draft get --workspace ./my_ws --json",
                "mby draft patch --title \"Cardiac Cycle\" --mode liveAgent --json",
                "mby draft comp add quiz --title \"Review Quiz\" --json",
                "mby draft spec add a1 callout --data '{\"tone\":\"clinical\",\"text\":\"**Pearl:** ...\"}' --json",
                "mby draft batch ./plan.json --workspace ./my_ws --json",
                "mby draft sync ./session.json --dry-run --workspace ./my_ws --json",
                "mby draft finalize --workspace ./my_ws --all-themes --verify --static-only --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        GetDraftHandler getHandler,
        ReplaceDraftHandler replaceHandler,
        MutateDraftHandler mutateHandler,
        BatchDraftMutationsHandler batchHandler,
        FinalizeDraftHandler finalizeHandler,
        SyncDraftFromSourceHandler syncHandler,
        ManagedSessionResolver sessionResolver) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            var workspace = context.GetOptionValue("workspace");
            string? resolvedSessionId = null;

            var explicitSession = context.GetOptionValue("session");
            if (!string.IsNullOrWhiteSpace(explicitSession))
            {
                var sessionRes = await sessionResolver.ResolveTargetSessionAsync(explicitSession, workingDirectory: null, context.CancellationToken);
                if (!sessionRes.IsSuccess)
                    return sessionRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                resolvedSessionId = sessionRes.Value.SessionId;
                workspace = sessionRes.Value.StorageDirectory;
            }
            else if (string.IsNullOrWhiteSpace(workspace))
            {
                var pointerSessionId = sessionResolver.TryReadPointerSessionId();
                if (!string.IsNullOrWhiteSpace(pointerSessionId))
                {
                    var sessionRes = await sessionResolver.ResolveTargetSessionAsync(pointerSessionId, workingDirectory: null, context.CancellationToken);
                    if (sessionRes.IsSuccess)
                    {
                        resolvedSessionId = sessionRes.Value.SessionId;
                        workspace = sessionRes.Value.StorageDirectory;
                    }
                }
            }
            var (emitSignal, suppressSignal, signalDir) = CliCommandHelpers.ResolveSignalOptions(context);
            var source = context.GetOptionValue("source");

            switch (sub)
            {
                case "get":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(
                            context.Console,
                            "Cli.InvalidArgs",
                            $"Unexpected positional argument '{context.PositionalArgs[1]}' for 'draft get'.",
                            context.GlobalOptions.Json,
                            hint: $"Did you mean '--workspace {context.PositionalArgs[1]}'?");

                    var rawView = context.GetOptionValue("view");
                    var view = string.IsNullOrWhiteSpace(rawView)
                        ? (context.GlobalOptions.Verbose ? "full" : "outline")
                        : rawView.Trim().ToLowerInvariant();
                    if (view is not ("outline" or "full"))
                        return CliResultExtensions.WriteValidationError(
                            context.Console,
                            "Cli.InvalidArgs",
                            $"Invalid --view '{rawView}' for 'draft get'. Use 'outline' or 'full'.",
                            context.GlobalOptions.Json);

                    var getRes = await getHandler.HandleAsync(new GetDraftQuery(workspace), context.CancellationToken);
                    if (!getRes.IsSuccess)
                        return getRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = view == "full"
                        ? (object)getRes.Value
                        : BuildDraftOutlinePayload(getRes.Value, context.GlobalOptions.Quiet);
                    CliCommandHelpers.WriteOutput(context, payload, FormatGetDraft(getRes.Value));
                    return ExitCodes.Success;
                }

                case "replace":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft replace <file|-> [--workspace dir] [--no-signal]", context.GlobalOptions.Json);

                    var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
                    if (errExit is not null) return errExit.Value;

                    var replaceRes = await replaceHandler.HandleAsync(
                        new ReplaceDraftCommand(workspace, filePath, inlineJson, emitSignal, signalDir, source, suppressSignal),
                        context.CancellationToken);
                    if (!replaceRes.IsSuccess)
                        return replaceRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = context.GlobalOptions.Verbose
                        ? (object)replaceRes.Value
                        : BuildDraftSyncSummaryPayload(replaceRes.Value, op: "replace", dryRun: null, quiet: context.GlobalOptions.Quiet);
                    CliCommandHelpers.WriteOutput(context, payload, FormatGetDraft(replaceRes.Value));
                    return ExitCodes.Success;
                }

                case "patch":
                    return await HandlePatchAsync(context, workspace, emitSignal, signalDir, source, suppressSignal);

                case "comp":
                    return await HandleCompAsync(context, workspace, emitSignal, signalDir, source, suppressSignal);

                case "spec":
                    return await HandleSpecAsync(context, workspace, emitSignal, signalDir, source, suppressSignal);

                case "batch":
                    return await HandleBatchAsync(context, workspace, emitSignal, signalDir, source, suppressSignal);

                case "sync":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft sync <session.json|wsId> [--dry-run] [--workspace dir] [--no-signal]", context.GlobalOptions.Json);

                    bool dryRun = context.HasFlag("dry-run");
                    var syncRes = await syncHandler.HandleAsync(
                        new SyncDraftFromSourceCommand(context.PositionalArgs[1], workspace, emitSignal, signalDir, source, suppressSignal, DryRun: dryRun),
                        context.CancellationToken);
                    if (!syncRes.IsSuccess)
                        return syncRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = context.GlobalOptions.Verbose
                        ? (object)syncRes.Value
                        : BuildDraftSyncSummaryPayload(syncRes.Value, op: "sync", dryRun: dryRun, quiet: context.GlobalOptions.Quiet);
                    CliCommandHelpers.WriteOutput(context, payload, FormatGetDraft(syncRes.Value));
                    return ExitCodes.Success;
                }

                case "finalize":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(
                            context.Console,
                            "Cli.InvalidArgs",
                            $"Unexpected positional argument '{context.PositionalArgs[1]}' for 'draft finalize'.",
                            context.GlobalOptions.Json,
                            hint: $"Did you mean '--workspace {context.PositionalArgs[1]}'?");

                    if (context.NamedOptions.ContainsKey("allow-placeholders"))
                        return CliResultExtensions.WriteValidationError(
                            context.Console,
                            "Cli.UnsupportedOption",
                            "Option '--allow-placeholders' is not supported for 'draft finalize'. Use '--placeholders'.",
                            context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseTimeoutOption(context, out int timeout, out int? timeoutErr))
                        return timeoutErr!.Value;

                    var exportTargetRes = DraftEnumParser.ParseOptionalExportTarget(context.GetOptionValue("export-target"));
                    if (!exportTargetRes.IsSuccess)
                        return exportTargetRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var exportTarget = exportTargetRes.Value ?? DraftExportTarget.WebApp;
                    var targetPlatform = context.GetOptionValue("target-platform");
                    if (string.IsNullOrWhiteSpace(targetPlatform))
                        targetPlatform = "desktop";

                    var finRes = await finalizeHandler.HandleAsync(
                        new FinalizeDraftCommand(
                            WorkspacePath: workspace,
                            AllowPlaceholders: context.HasFlag("placeholders"),
                            OutputDirectory: context.GetOptionValue("out"),
                            OutputParentDirectory: context.GetOptionValue("out-parent"),
                            IncludeAllThemes: context.HasFlag("all-themes"),
                            VerifyWeb: context.HasFlag("verify"),
                            StaticVerifyOnly: context.HasFlag("static-only"),
                            VerifyTimeoutSeconds: timeout,
                            EmitSignal: emitSignal,
                            SignalDirectory: signalDir,
                            ExportTarget: exportTarget,
                            PackageOutputPath: context.GetOptionValue("package-out"),
                            TargetPlatform: targetPlatform,
                            IncludeLayout: context.HasFlag("include-layout"),
                            Source: source,
                            SuppressSignal: suppressSignal,
                            ThemeOverride: context.GetOptionValue("theme"),
                            SessionId: resolvedSessionId,
                            SingleFile: context.HasFlag("single-file")),
                        context.CancellationToken);
                    if (!finRes.IsSuccess)
                        return finRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var r = finRes.Value;
                    object payload = context.GlobalOptions.Quiet
                        ? new
                        {
                            r.TargetId,
                            r.ExportTarget,
                            r.WebAppDirectory,
                            r.IndexHtmlPath,
                            r.PackagePath,
                            verifyPassed = r.Verify?.Passed
                        }
                        : r;
                    var text = r.ExportTarget switch
                    {
                        DraftExportTarget.Mbypkg => $"Finalized {r.TargetId} -> {r.PackagePath}",
                        DraftExportTarget.Both => $"Finalized {r.TargetId} -> {r.WebAppDirectory} & {r.PackagePath}",
                        _ => $"Finalized {r.TargetId} -> {r.WebAppDirectory}"
                    };
                    CliCommandHelpers.WriteOutput(context, payload, text);
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown draft subcommand '{sub}'. Use 'get', 'replace', 'patch', 'comp', 'spec', 'batch', 'sync', or 'finalize'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleBatchAsync(
            CliInvocationContext context,
            string? workspace,
            bool emitSignal,
            string? signalDir,
            string? source,
            bool suppressSignal)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft batch <plan.json|-> [--workspace dir] [--no-validate] [--no-signal]", context.GlobalOptions.Json);

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
            if (errExit is not null) return errExit.Value;

            string rawJson;
            if (inlineJson is not null)
            {
                rawJson = inlineJson;
            }
            else
            {
                var fullPath = Path.GetFullPath(filePath!);
                if (!File.Exists(fullPath))
                    return CliResultExtensions.WriteNotFoundError(context.Console, "Json.FileNotFound", $"Batch plan file '{filePath}' was not found.", context.GlobalOptions.Json);
                rawJson = (await File.ReadAllTextAsync(fullPath, context.CancellationToken)).TrimStart('\uFEFF');
            }

            List<DraftBatchStep>? steps;
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    steps = JsonSerializer.Deserialize<List<DraftBatchStep>>(rawJson, MeloberryJsonOptions.LenientCamelCase);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                         doc.RootElement.TryGetProperty("steps", out var stepsEl) &&
                         stepsEl.ValueKind == JsonValueKind.Array)
                {
                    steps = JsonSerializer.Deserialize<List<DraftBatchStep>>(stepsEl.GetRawText(), MeloberryJsonOptions.LenientCamelCase);
                }
                else
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Json.ParseError",
                        "Batch plan must be a JSON array of steps or an object with a 'steps' array.",
                        context.GlobalOptions.Json);
                }
            }
            catch (JsonException ex)
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", $"Invalid batch plan JSON: {ex.Message}", context.GlobalOptions.Json);
            }

            var batchRes = await batchHandler.HandleAsync(
                new BatchDraftMutationsCommand(
                    WorkspacePath: workspace,
                    Steps: steps ?? [],
                    EmitSignal: emitSignal,
                    SignalDirectory: signalDir,
                    Source: source,
                    ValidateContent: !context.HasFlag("no-validate"),
                    SuppressSignal: suppressSignal),
                context.CancellationToken);
            if (!batchRes.IsSuccess)
                return batchRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = batchRes.Value;
            object payload;
            if (context.GlobalOptions.Quiet)
            {
                payload = new
                {
                    v.StepsApplied,
                    isReady = v.Readiness.IsReady,
                    v.Readiness.FilledSpecs,
                    v.Readiness.TotalSpecs
                };
            }
            else if (context.GlobalOptions.Verbose)
            {
                payload = v;
            }
            else
            {
                payload = new
                {
                    v.WorkspacePath,
                    v.StepsApplied,
                    v.Results,
                    readiness = new
                    {
                        v.Readiness.IsReady,
                        v.Readiness.TotalSpecs,
                        v.Readiness.FilledSpecs,
                        v.Readiness.MissingSpecs,
                        v.Readiness.InvalidSpecs
                    }
                };
            }

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Applied {v.StepsApplied} batch step(s) to {v.WorkspacePath} (ready={v.Readiness.IsReady}, {v.Readiness.FilledSpecs}/{v.Readiness.TotalSpecs} filled).");
            return ExitCodes.Success;
        }

        private async Task<int> HandlePatchAsync(
            CliInvocationContext context,
            string? workspace,
            bool emitSignal,
            string? signalDir,
            string? source,
            bool suppressSignal)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[1]}' for 'draft patch'.",
                    context.GlobalOptions.Json,
                    hint: $"Did you mean '--workspace {context.PositionalArgs[1]}'?");

            if (context.HasFlag("placeholders"))
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.UnsupportedOption",
                    "Option '--placeholders' is not supported for 'draft patch'. Use '--allow-placeholders true|false'.",
                    context.GlobalOptions.Json);

            DraftWorkflowMode? workflowMode = null;
            if (context.NamedOptions.ContainsKey("mode"))
            {
                var rawMode = context.GetOptionValue("mode") ?? string.Empty;
                if (!DraftEnumParser.TryParseWorkflowMode(rawMode, out var parsedMode))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --mode '{rawMode}'. Use 'direct' or 'liveAgent'.", context.GlobalOptions.Json);
                workflowMode = parsedMode;
            }

            bool? usePdf = null;
            if (context.NamedOptions.ContainsKey("use-pdf"))
            {
                var rawBool = context.GetOptionValue("use-pdf") ?? string.Empty;
                if (!bool.TryParse(rawBool, out var parsedBool))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --use-pdf '{rawBool}'. Pass 'true' or 'false'.", context.GlobalOptions.Json);
                usePdf = parsedBool;
            }

            bool? allowPlaceholders = null;
            if (context.NamedOptions.ContainsKey("allow-placeholders"))
            {
                var rawBool = context.GetOptionValue("allow-placeholders") ?? string.Empty;
                if (!bool.TryParse(rawBool, out var parsedBool))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --allow-placeholders '{rawBool}'. Pass 'true' or 'false'.", context.GlobalOptions.Json);
                allowPlaceholders = parsedBool;
            }

            var cmd = new MutateDraftCommand(
                Mutation: new DraftMutation.PatchMeta(
                    Title: context.GetOptionValue("title"),
                    HasTitle: context.NamedOptions.ContainsKey("title"),
                    Description: context.GetOptionValue("desc"),
                    HasDescription: context.NamedOptions.ContainsKey("desc"),
                    WorkflowMode: workflowMode,
                    UsePdfExtraction: usePdf,
                    AllowPlaceholdersOnFinalize: allowPlaceholders,
                    SourceText: context.GetOptionValue("source-text"),
                    HasSourceText: context.NamedOptions.ContainsKey("source-text")),
                WorkspacePath: workspace,
                EmitSignal: emitSignal,
                SignalDirectory: signalDir,
                Source: source,
                SuppressSignal: suppressSignal);

            return await FinishMutateAsync(context, mutateHandler.HandleAsync(cmd, context.CancellationToken));
        }

        private async Task<int> HandleCompAsync(
            CliInvocationContext context,
            string? workspace,
            bool emitSignal,
            string? signalDir,
            string? source,
            bool suppressSignal)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp <add|rename|rm|move> ...", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            switch (action)
            {
                case "add":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp add <article|quiz> [--title \"...\"]", context.GlobalOptions.Json);

                    if (!DraftEnumParser.TryParseComponentKind(context.PositionalArgs[2], out var kind))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid component kind '{context.PositionalArgs[2]}'. Use 'article' or 'quiz'.", context.GlobalOptions.Json);

                    var title = context.GetOptionValue("title");
                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.AddComponent(kind, title), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "rename":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp rename <compId> --title <newTitle>", context.GlobalOptions.Json);

                    var compId = context.PositionalArgs[2];
                    var title = context.GetOptionValue("title");
                    if (string.IsNullOrWhiteSpace(title))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Component rename requires a non-empty --title.", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.RenameComponent(compId, title), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "rm":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp rm <compId>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.RemoveComponent(context.PositionalArgs[2]), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "move":
                {
                    if (context.PositionalArgs.Count != 4 || !int.TryParse(context.PositionalArgs[3], out int targetIdx))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp move <compId> <0-based-index>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.MoveComponent(context.PositionalArgs[2], targetIdx), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown draft comp action '{action}'. Use 'add', 'rename', 'rm', or 'move'.", context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleSpecAsync(
            CliInvocationContext context,
            string? workspace,
            bool emitSignal,
            string? signalDir,
            string? source,
            bool suppressSignal)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec <add|update|rm|move|clone|move-to|set-content> ...", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            switch (action)
            {
                case "add":
                {
                    if (context.PositionalArgs.Count < 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec add <compId> <topic> [--qty n] [--subtype s] [--modes csv] [--notes s] [--data json|-] [--body-file path]", context.GlobalOptions.Json);

                    var compId = context.PositionalArgs[2];
                    var topic = context.PositionalArgs[3];

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "qty", 1, 50, 1, out int qty, out int? qtyErr))
                        return qtyErr!.Value;

                    var (contentMode, dataEl, bodyFile, contentErr) = await ResolveContentOptionsAsync(context);
                    if (contentErr is not null) return contentErr.Value;

                    var hasModes = context.NamedOptions.ContainsKey("modes");
                    var modes = hasModes ? ParseModes(context.GetOptionValues("modes")) : null;

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Mutation: new DraftMutation.AddSpec(
                                    ComponentId: compId,
                                    Topic: topic,
                                    Quantity: qty,
                                    Subtype: context.GetOptionValue("subtype"),
                                    Modes: modes,
                                    Notes: context.GetOptionValue("notes"),
                                    ContentMode: contentMode,
                                    Data: dataEl,
                                    BodyFile: bodyFile),
                                WorkspacePath: workspace,
                                EmitSignal: emitSignal,
                                SignalDirectory: signalDir,
                                Source: source,
                                SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "update":
                {
                    if (context.PositionalArgs.Count != 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec update <compId> <specId> [--subtype s] [--notes s] [--modes csv]", context.GlobalOptions.Json);

                    var hasModes = context.NamedOptions.ContainsKey("modes");
                    var modes = hasModes ? ParseModes(context.GetOptionValues("modes")) : null;

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Mutation: new DraftMutation.UpdateSpec(
                                    ComponentId: context.PositionalArgs[2],
                                    SpecId: context.PositionalArgs[3],
                                    Subtype: context.GetOptionValue("subtype"),
                                    HasSubtype: context.NamedOptions.ContainsKey("subtype"),
                                    Notes: context.GetOptionValue("notes"),
                                    HasNotes: context.NamedOptions.ContainsKey("notes"),
                                    Modes: modes,
                                    HasModes: hasModes),
                                WorkspacePath: workspace,
                                EmitSignal: emitSignal,
                                SignalDirectory: signalDir,
                                Source: source,
                                SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "rm":
                {
                    if (context.PositionalArgs.Count != 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec rm <compId> <specId>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.RemoveSpec(context.PositionalArgs[2], context.PositionalArgs[3]), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "move":
                {
                    if (context.PositionalArgs.Count != 5 || !int.TryParse(context.PositionalArgs[4], out int targetIdx))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec move <compId> <specId> <0-based-index>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.MoveSpec(context.PositionalArgs[2], context.PositionalArgs[3], targetIdx), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "clone":
                {
                    if (context.PositionalArgs.Count != 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec clone <compId> <specId>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(new DraftMutation.CloneSpec(context.PositionalArgs[2], context.PositionalArgs[3]), workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken));
                }

                case "move-to":
                {
                    if (context.PositionalArgs.Count is < 5 or > 6)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec move-to <sourceCompId> <specId> <targetCompId> [0-based-index]", context.GlobalOptions.Json);

                    int? targetIdx = null;
                    if (context.PositionalArgs.Count == 6)
                    {
                        if (!int.TryParse(context.PositionalArgs[5], out int parsed))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid target index '{context.PositionalArgs[5]}'. Expected 0-based integer.", context.GlobalOptions.Json);
                        targetIdx = parsed;
                    }

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Mutation: new DraftMutation.MoveSpecTo(
                                    SourceComponentId: context.PositionalArgs[2],
                                    SpecId: context.PositionalArgs[3],
                                    TargetComponentId: context.PositionalArgs[4],
                                    TargetIndex: targetIdx),
                                WorkspacePath: workspace,
                                EmitSignal: emitSignal,
                                SignalDirectory: signalDir,
                                Source: source,
                                SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "set-content":
                {
                    if (context.PositionalArgs.Count is < 4 or > 5 ||
                        (context.PositionalArgs.Count == 5 && !string.Equals(context.PositionalArgs[4], "-", StringComparison.Ordinal)))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec set-content <compId> <specId> [--clear | --data json|- | --body-file path]", context.GlobalOptions.Json);

                    var (contentMode, dataEl, bodyFile, contentErr) = await ResolveContentOptionsAsync(context);
                    if (contentErr is not null) return contentErr.Value;
                    if (!contentMode.HasValue)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Specify --clear, --data <json|->, or --body-file <path>.", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Mutation: new DraftMutation.SetSpecContent(
                                    ComponentId: context.PositionalArgs[2],
                                    SpecId: context.PositionalArgs[3],
                                    ContentMode: contentMode.Value,
                                    Data: dataEl,
                                    BodyFile: bodyFile),
                                WorkspacePath: workspace,
                                EmitSignal: emitSignal,
                                SignalDirectory: signalDir,
                                Source: source,
                                SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown draft spec action '{action}'. Use 'add', 'update', 'rm', 'move', 'clone', 'move-to', or 'set-content'.", context.GlobalOptions.Json);
            }
        }

        private static async Task<(BlueprintContentMode? Mode, JsonElement? Data, string? BodyFile, int? ErrorExit)> ResolveContentOptionsAsync(
            CliInvocationContext context)
        {
            bool hasClear = context.HasFlag("clear");
            bool hasData = context.NamedOptions.ContainsKey("data");
            bool hasBodyFile = context.NamedOptions.ContainsKey("body-file");
            bool hasPositionalDash = context.PositionalArgs.Count == 5 && string.Equals(context.PositionalArgs[4], "-", StringComparison.Ordinal);

            if (hasClear)
            {
                if (hasData || hasBodyFile || hasPositionalDash)
                {
                    int err = CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--clear' cannot be combined with '--data' or '--body-file'.", context.GlobalOptions.Json);
                    return (null, null, null, err);
                }
                return (BlueprintContentMode.None, null, null, null);
            }

            JsonElement? parsedData = null;
            if (hasData || hasPositionalDash)
            {
                var rawOpt = hasData ? (context.GetOptionValue("data") ?? string.Empty) : "-";
                var rawJson = string.Equals(rawOpt, "-", StringComparison.Ordinal)
                    ? (await context.Console.In.ReadToEndAsync(context.CancellationToken)).TrimStart('\uFEFF')
                    : rawOpt;
                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        int err = CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--data' must be a JSON object.", context.GlobalOptions.Json);
                        return (null, null, null, err);
                    }
                    parsedData = doc.RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    int err = CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", $"Invalid JSON for '--data': {ex.Message}", context.GlobalOptions.Json);
                    return (null, null, null, err);
                }
            }

            if (hasBodyFile)
                return (BlueprintContentMode.BodyFile, parsedData, context.GetOptionValue("body-file"), null);

            if (parsedData is not null)
                return (BlueprintContentMode.Data, parsedData, null, null);

            return (null, null, null, null);
        }

        private static IReadOnlyList<string> ParseModes(IReadOnlyList<string> values)
        {
            var result = new List<string>();
            foreach (var v in values)
            {
                if (string.IsNullOrWhiteSpace(v)) continue;
                foreach (var part in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        result.Add(part);
                }
            }
            return result;
        }

        private static async Task<int> FinishMutateAsync(
            CliInvocationContext context,
            Task<Result<MutateDraftResponse>> task)
        {
            var result = await task;
            if (!result.IsSuccess)
                return result.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = result.Value;
            if (context.GlobalOptions.Json && !context.GlobalOptions.Verbose)
            {
                object compact = context.GlobalOptions.Quiet
                    ? new { op = r.Op, summary = r.Summary, targetComponentId = r.TargetComponentId, targetSpecId = r.TargetSpecId }
                    : new
                    {
                        workspacePath = r.WorkspacePath,
                        op = r.Op,
                        summary = r.Summary,
                        targetComponentId = r.TargetComponentId,
                        targetSpecId = r.TargetSpecId,
                        signalPath = r.SignalPath
                    };
                CliCommandHelpers.WriteOutput(context, compact, r.Summary);
                return ExitCodes.Success;
            }

            CliCommandHelpers.WriteOutput(context, r, r.Summary);
            return ExitCodes.Success;
        }

        private static object BuildDraftOutlinePayload(GetDraftResponse res, bool quiet)
        {
            var d = res.Draft;
            var comps = d.Components ?? [];
            int totalSpecs = comps.Sum(c => c.OrderedItems?.Count ?? 0);
            int filledSpecs = comps.Sum(c => c.OrderedItems?.Count(i => i.Content is not null && i.Content.Mode != BlueprintContentMode.None) ?? 0);

            if (quiet)
            {
                return new
                {
                    workspacePath = res.WorkspacePath,
                    view = "outline",
                    title = d.Title,
                    workflowMode = d.WorkflowMode,
                    componentCount = comps.Count,
                    specCount = totalSpecs,
                    filledSpecs
                };
            }

            return new
            {
                workspacePath = res.WorkspacePath,
                view = "outline",
                draft = new
                {
                    title = d.Title,
                    description = d.Description,
                    workflowMode = d.WorkflowMode,
                    workingDirectory = d.WorkingDirectory,
                    usePdfExtraction = d.UsePdfExtraction,
                    allowPlaceholdersOnFinalize = d.AllowPlaceholdersOnFinalize,
                    agentsMdExists = d.AgentsMdExists,
                    attachmentCount = d.Attachments?.Count ?? 0,
                    hasSourceText = !string.IsNullOrWhiteSpace(d.SourceText),
                    componentCount = comps.Count,
                    specCount = totalSpecs,
                    filledSpecs,
                    components = comps.Select(c => new
                    {
                        id = c.Id,
                        kind = c.Kind,
                        title = c.Title,
                        specCount = c.OrderedItems?.Count ?? 0,
                        specs = (c.OrderedItems ?? []).Select(s => new
                        {
                            id = s.Id,
                            topic = s.Topic,
                            subtype = s.Subtype,
                            notes = s.Notes,
                            contentMode = s.Content?.Mode ?? BlueprintContentMode.None,
                            bodyFile = s.Content?.BodyFile,
                            hasData = s.Content?.Data.HasValue == true
                        }).ToList()
                    }).ToList()
                }
            };
        }

        private static object BuildDraftSyncSummaryPayload(GetDraftResponse res, string op, bool? dryRun, bool quiet)
        {
            var d = res.Draft;
            var comps = d.Components ?? [];
            int totalSpecs = comps.Sum(c => c.OrderedItems?.Count ?? 0);
            int filledSpecs = comps.Sum(c => c.OrderedItems?.Count(i => i.Content is not null && i.Content.Mode != BlueprintContentMode.None) ?? 0);

            return new
            {
                workspacePath = res.WorkspacePath,
                op,
                dryRun,
                title = d.Title,
                componentCount = comps.Count,
                specCount = totalSpecs,
                filledSpecs,
                components = quiet
                    ? null
                    : comps.Select(c => new
                    {
                        id = c.Id,
                        kind = c.Kind,
                        title = c.Title,
                        specCount = c.OrderedItems?.Count ?? 0
                    }).ToList()
            };
        }

        private static string FormatGetDraft(GetDraftResponse res)
        {
            var d = res.Draft;
            var sb = new StringBuilder();
            sb.AppendLine($"Draft: {d.Title ?? "Study Module"} [{d.WorkflowMode}]");
            sb.AppendLine($"Workspace: {res.WorkspacePath}");
            foreach (var comp in d.Components ?? [])
                sb.AppendLine($"  - {comp.Id} [{comp.Kind}] \"{comp.Title}\" ({comp.OrderedItems?.Count ?? 0} spec(s))");
            return sb.ToString().TrimEnd();
        }
    }
}
