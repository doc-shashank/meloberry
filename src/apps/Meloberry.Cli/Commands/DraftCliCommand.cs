using System.Text;
using System.Text.Json;
using Meloberry.Application.Drafting;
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
    private const string UsageText = "draft <get|replace|patch|comp|spec|sync|finalize> [args...] [--workspace dir] [--no-signal]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "placeholders", "all-themes", "single-file", "verify", "static-only", "no-signal", "clear", "dry-run", "include-layout"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "session", "view", "title", "desc", "mode",
        "use-melomg", "allow-placeholders", "source-text", "subtype", "qty", "notes", "modes",
        "data", "body-file", "source", "out", "out-parent", "timeout", "signal-dir",
        "export-target", "package-out", "target-platform", "theme"
    };

    public DraftCliCommand()
        : base(new CommandDescriptor(
            Verb: "draft",
            Usage: UsageText,
            Description: "Manages the workspace study draft (.meloberry/draft.json) and atomically finalizes it into a compiled WebApp.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Subcommands: 'get [--view outline|full]', 'replace <file|->', 'patch [opts]', 'comp <add|rename|rm|move>', 'spec <add|update|rm|move|clone|move-to|set-content>', 'sync <session.json|wsId> [--dry-run]', 'finalize'. Indices for 'comp move', 'spec move', and 'spec move-to' are 0-based. Pass '--verbose' to include full inline draft payloads on mutations/sync.",
            OptionsHelp:
            [
                "--session <id>                Target managed LocalAppData session ID (auto-detected from .meloberry-session if present).",
                "--workspace <dir>             Target workspace directory (defaults to CWD or .meloberry-session pointer).",
                "--view <outline|full>         Output detail on 'draft get': 'outline' (default, omits inline data blobs) or 'full'.",
                "--title / --desc <text>       Draft/component title or description (pass \"\" to clear).",
                "--mode <mode>                 Workflow mode: 'direct' or 'liveAgent'.",
                "--use-melomg <true|false>     Enable or disable melomg PDF figure extraction guidance.",
                "--allow-placeholders <bool>   Persist allowPlaceholdersOnFinalize on 'draft patch'.",
                "--source-text <text>          Update or clear (\"\") inline draft source notes.",
                "--qty <1..50>                 Quantity for 'draft spec add' (default 1).",
                "--subtype <str>               Spec subtype on 'spec add'/'update' (pass \"\" to clear).",
                "--modes <csv>                 Comma-separated modes on 'spec add'/'update' (pass \"\" to clear).",
                "--notes <str>                 Topic notes on 'spec add'/'update' (pass \"\" to clear).",
                "--data <json|->               Structured spec JSON object (or '-' to read stdin) on 'spec add'/'set-content'.",
                "--body-file <relPath>         Workspace-confined plain Markdown file (.md/.markdown) for text/callout/table/link/diff.",
                "--clear                       Clear content back to None on 'draft spec set-content'.",
                "--placeholders                Allow placeholders during 'draft finalize'.",
                "-o, --out <webDir>            Explicit WebApp output directory on 'draft finalize'.",
                "--out-parent <dir>            Parent directory for '<slug>_web' / '<slug>.mbypkg' output on 'draft finalize'.",
                "--export-target <target>      Output target on 'draft finalize': 'webApp' (default), 'mbypkg', or 'both'.",
                "--package-out <path>          Explicit .mbypkg output path on 'draft finalize' (for 'mbypkg' or 'both').",
                "--target-platform <platform>  Package platform on 'draft finalize': 'desktop' (default) or 'android'.",
                "--include-layout              Bundle non-default layouts inside exported .mbypkg on 'draft finalize'.",
                "--theme <theme>               Override default WebApp theme ('berry', 'light', 'dark', or 'paper') on 'draft finalize'.",
                "--all-themes                  Emit all 4 CSS themes and postMessage bridge on 'draft finalize' (enabled by default).",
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
                "mby draft comp move q1 0 --json",
                "mby draft spec add a1 callout --data '{\"tone\":\"clinical\",\"text\":\"**Pearl:** ...\"}' --json",
                "mby draft spec set-content a1 text_1 --body-file content/01_intro.md --json",
                "mby draft sync ./session.json --dry-run --workspace ./my_ws --json",
                "mby draft finalize --workspace ./my_ws --all-themes --verify --static-only --json"
            ]))
    {
    }

    public sealed class Handler(
        GetDraftHandler getHandler,
        ReplaceDraftHandler replaceHandler,
        MutateDraftHandler mutateHandler,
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
                        : BuildDraftOutlinePayload(getRes.Value);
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

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        finalizeHandler.HandleAsync(
                            new FinalizeDraftCommand(
                                WorkspacePath: workspace,
                                AllowPlaceholders: context.HasFlag("placeholders"),
                                OutputDirectory: context.GetOptionValue("out"),
                                OutputParentDirectory: context.GetOptionValue("out-parent"),
                                IncludeAllThemes: context.HasFlag("all-themes") || true,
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
                            context.CancellationToken),
                        r => r.ExportTarget switch
                        {
                            DraftExportTarget.Mbypkg => $"Finalized {r.TargetId} -> {r.PackagePath}",
                            DraftExportTarget.Both => $"Finalized {r.TargetId} -> {r.WebAppDirectory} & {r.PackagePath}",
                            _ => $"Finalized {r.TargetId} -> {r.WebAppDirectory}"
                        });
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown draft subcommand '{sub}'. Use 'get', 'replace', 'patch', 'comp', 'spec', 'sync', or 'finalize'.",
                        context.GlobalOptions.Json);
            }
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

            bool? useMelomg = null;
            if (context.NamedOptions.ContainsKey("use-melomg"))
            {
                var rawBool = context.GetOptionValue("use-melomg") ?? string.Empty;
                if (!bool.TryParse(rawBool, out var parsedBool))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --use-melomg '{rawBool}'. Pass 'true' or 'false'.", context.GlobalOptions.Json);
                useMelomg = parsedBool;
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
                    UseMelomgForPdfs: useMelomg,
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

                    int qty = 1;
                    var rawQty = context.GetOptionValue("qty");
                    if (rawQty is not null && (!int.TryParse(rawQty, out qty) || qty is < 1 or > 50))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --qty '{rawQty}'. Expected integer 1..50.", context.GlobalOptions.Json);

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
            {
                return (BlueprintContentMode.BodyFile, parsedData, context.GetOptionValue("body-file"), null);
            }

            if (parsedData is not null)
            {
                return (BlueprintContentMode.Data, parsedData, null, null);
            }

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

        private static object BuildDraftOutlinePayload(GetDraftResponse res)
        {
            var d = res.Draft;
            var comps = d.Components ?? [];
            int totalSpecs = comps.Sum(c => c.OrderedItems?.Count ?? 0);
            int filledSpecs = comps.Sum(c => c.OrderedItems?.Count(i => i.Content is not null && i.Content.Mode != BlueprintContentMode.None) ?? 0);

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
                    useMelomgForPdfs = d.UseMelomgForPdfs,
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
