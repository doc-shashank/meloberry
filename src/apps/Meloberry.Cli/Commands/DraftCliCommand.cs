using System.Text;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Cli.Commands;

public sealed class DraftCliCommand : CliCommand
{
    private const string UsageText = "draft <get|replace|patch|comp|spec|batch|sync|finalize> [args...] [--workspace dir] [--signal|--no-signal]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "placeholders", "all-themes", "verify", "static-only", "signal", "no-signal", "clear", "no-validate"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "title", "desc", "container", "format", "authoring-format", "mode",
        "use-melomg", "allow-placeholders", "source-text", "subtype", "qty", "notes", "modes",
        "raw", "file", "image", "caption", "alt", "source", "out", "out-parent", "timeout", "signal-dir"
    };

    public DraftCliCommand()
        : base(new CommandDescriptor(
            Verb: "draft",
            Usage: UsageText,
            Description: "Manages the workspace study draft (.meloberry/draft.json) and atomically finalizes it into a compiled WebApp.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Subcommands: 'get', 'replace <file|->', 'patch [opts]', 'comp <add|rename|rm|move>', 'spec <add|update|rm|move|clone|move-to|set-content>', 'batch <file|->', 'sync <src|wsId>', 'finalize'. Indices for 'comp move', 'spec move', and 'spec move-to' are 0-based.",
            OptionsHelp:
            [
                "--workspace <dir>             Target workspace directory (defaults to CWD).",
                "--title / --desc <text>       Draft/component title or description (pass \"\" to clear).",
                "--container <kind>            'session'.",
                "--format / --authoring-format 'markdownDirectory', 'singleMarkdown', or 'json'.",
                "--mode <mode>                 Workflow mode: 'direct', 'liveAgent', or 'classicPrompt'.",
                "--use-melomg <true|false>     Enable or disable melomg PDF figure extraction guidance.",
                "--allow-placeholders <bool>   Persist allowPlaceholdersOnFinalize on 'draft patch'.",
                "--source-text <text>          Update or clear (\"\") inline draft source notes.",
                "--qty <1..50>                 Quantity for 'draft spec add' (default 1).",
                "--subtype <str>               Spec subtype on 'spec add'/'update' (pass \"\" to clear).",
                "--modes <csv>                 Comma-separated modes on 'spec add'/'update' (pass \"\" to clear).",
                "--notes <str>                 Topic notes on 'spec add'/'update' (pass \"\" to clear).",
                "--raw <text|->                Inline raw Markdown text (or '-' to read stdin) on 'spec add'/'set-content'.",
                "--file <relPath>              Workspace-confined Markdown file (.md/.markdown) on 'spec add'/'set-content'.",
                "--image <relPath>             Workspace-confined image file (can be combined with --raw, --caption, --alt).",
                "--caption / --alt <text>      Optional caption and alt text for image content.",
                "--clear                       Clear content back to None on 'draft spec set-content'.",
                "--placeholders                Allow placeholders during 'draft finalize'.",
                "-o, --out <webDir>            Explicit WebApp output directory on 'draft finalize'.",
                "--out-parent <dir>            Parent directory for '<slug>_web' output on 'draft finalize'.",
                "--all-themes                  Emit all 4 CSS themes and postMessage bridge on 'draft finalize'.",
                "--verify / --static-only      Verify built WebApp on 'draft finalize' (--timeout 5..180).",
                "--signal / --no-signal        Emit (default) or suppress .meloberry/events.jsonl signal.",
                "--no-validate                 Skip content validation during 'draft batch'.",
                "--signal-dir <dir>            Override directory for .meloberry/events.jsonl.",
                "--source <label>              Optional producer source tag for draft_updated signals."
            ],
            Examples:
            [
                "mby draft get --workspace ./my_ws --json",
                "mby draft patch --title \"Cardiac Cycle\" --mode liveAgent --signal --json",
                "mby draft comp add quiz --title \"Review Quiz\" --json",
                "mby draft comp move q1 0 --json",
                "mby draft spec add a1 callout --subtype clinical --raw \"**Pearl:** ...\" --json",
                "mby draft spec set-content a1 image_1 --image assets/fig.png --caption \"Fig 1\" --json",
                "mby draft finalize --workspace ./my_ws --all-themes --verify --static-only --json"
            ]))
    {
    }

    public sealed class Handler(
        GetDraftHandler getHandler,
        ReplaceDraftHandler replaceHandler,
        MutateDraftHandler mutateHandler,
        FinalizeDraftHandler finalizeHandler,
        BatchDraftMutationsHandler batchHandler,
        SyncDraftFromSourceHandler syncHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            var workspace = context.GetOptionValue("workspace");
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

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        getHandler.HandleAsync(new GetDraftQuery(workspace), context.CancellationToken),
                        FormatGetDraft);
                }

                case "replace":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft replace <file|-> [--workspace dir] [--signal]", context.GlobalOptions.Json);

                    var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
                    if (errExit is not null) return errExit.Value;

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        replaceHandler.HandleAsync(
                            new ReplaceDraftCommand(workspace, filePath, inlineJson, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken),
                        FormatGetDraft);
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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft sync <src|wsId> [--workspace dir] [--no-signal]", context.GlobalOptions.Json);

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        syncHandler.HandleAsync(
                            new SyncDraftFromSourceCommand(context.PositionalArgs[1], workspace, emitSignal, signalDir, source, suppressSignal),
                            context.CancellationToken),
                        FormatGetDraft);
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

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        finalizeHandler.HandleAsync(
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
                                Source: source,
                                SuppressSignal: suppressSignal),
                            context.CancellationToken),
                        r => $"Finalized {r.TargetId} -> {r.WebAppDirectory}");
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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft batch <file|-> [--no-validate] [--workspace dir] [--no-signal]", context.GlobalOptions.Json);

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
            if (errExit is not null) return errExit.Value;

            if (inlineJson is null)
            {
                if (Directory.Exists(filePath!))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Batch path '{filePath}' is a directory; expected a JSON file.", context.GlobalOptions.Json);
                if (!File.Exists(filePath!))
                    return CliResultExtensions.WriteNotFoundError(context.Console, "Json.FileNotFound", $"Batch file '{filePath}' was not found.", context.GlobalOptions.Json);
            }

            string rawJson = inlineJson ?? await File.ReadAllTextAsync(filePath!, context.CancellationToken);
            rawJson = rawJson.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(rawJson))
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Batch plan JSON cannot be empty.", context.GlobalOptions.Json);

            IReadOnlyList<DraftBatchStep>? steps = null;
            try
            {
                using var doc = JsonDocument.Parse(rawJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    steps = JsonSerializer.Deserialize<List<DraftBatchStep>>(rawJson, MeloberryJsonOptions.LenientCamelCase);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("steps", out var stepsEl))
                {
                    steps = JsonSerializer.Deserialize<List<DraftBatchStep>>(stepsEl.GetRawText(), MeloberryJsonOptions.LenientCamelCase);
                }
                else
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Batch JSON must be an array of steps or an object with a 'steps' array.", context.GlobalOptions.Json);
                }
            }
            catch (JsonException ex)
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", $"Invalid batch JSON: {ex.Message}", context.GlobalOptions.Json);
            }

            if (steps is not null && steps.Any(s => s is null))
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Batch steps array cannot contain null entries.", context.GlobalOptions.Json);

            var cmd = new BatchDraftMutationsCommand(
                WorkspacePath: workspace,
                Steps: steps ?? [],
                EmitSignal: emitSignal,
                SignalDirectory: signalDir,
                Source: source,
                ValidateContent: !context.HasFlag("no-validate"),
                PublishBusEvents: true,
                SuppressSignal: suppressSignal);

            return await CliCommandHelpers.FinishAsync(
                context,
                batchHandler.HandleAsync(cmd, context.CancellationToken),
                r => $"Applied {r.StepsApplied} batch step(s). Readiness: {(r.Readiness.IsReady ? "READY" : "INCOMPLETE")}");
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

            BlueprintContainerKind? container = null;
            if (context.NamedOptions.ContainsKey("container"))
            {
                var raw = context.GetOptionValue("container") ?? string.Empty;
                if (!DraftEnumParser.TryParseContainer(raw, out var parsed))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --container '{raw}'. Use 'session'.", context.GlobalOptions.Json);
                container = parsed;
            }

            DraftAuthoringFormat? authoringFormat = null;
            var rawFmt = context.GetOptionValue("authoring-format") ?? context.GetOptionValue("format");
            if (rawFmt is not null)
            {
                if (!DraftEnumParser.TryParseAuthoringFormat(rawFmt, out var parsedFmt))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid authoring format '{rawFmt}'. Use 'markdownDirectory', 'singleMarkdown', or 'json'.", context.GlobalOptions.Json);
                authoringFormat = parsedFmt;
            }

            DraftWorkflowMode? workflowMode = null;
            if (context.NamedOptions.ContainsKey("mode"))
            {
                var rawMode = context.GetOptionValue("mode") ?? string.Empty;
                if (!DraftEnumParser.TryParseWorkflowMode(rawMode, out var parsedMode))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --mode '{rawMode}'. Use 'direct', 'liveAgent', or 'classicPrompt'.", context.GlobalOptions.Json);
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
                Op: "patch-meta",
                WorkspacePath: workspace,
                Title: context.GetOptionValue("title"),
                HasTitle: context.NamedOptions.ContainsKey("title"),
                Description: context.GetOptionValue("desc"),
                HasDescription: context.NamedOptions.ContainsKey("desc"),
                Container: container,
                AuthoringFormat: authoringFormat,
                WorkflowMode: workflowMode,
                UseMelomgForPdfs: useMelomg,
                AllowPlaceholdersOnFinalize: allowPlaceholders,
                SourceText: context.GetOptionValue("source-text"),
                HasSourceText: context.NamedOptions.ContainsKey("source-text"),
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
                    if (context.PositionalArgs.Count < 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp add <article|quiz> [--title \"...\"]", context.GlobalOptions.Json);

                    if (!DraftEnumParser.TryParseComponentKind(context.PositionalArgs[2], out var kind))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid component kind '{context.PositionalArgs[2]}'. Use 'article' or 'quiz'.", context.GlobalOptions.Json);

                    var title = context.GetOptionValue("title") ?? (context.PositionalArgs.Count >= 4 ? context.PositionalArgs[3] : null);
                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("add-comp", workspace, Title: title, ComponentKind: kind, EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "rename":
                {
                    if (context.PositionalArgs.Count < 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp rename <compId> <newTitle> | --title <newTitle>", context.GlobalOptions.Json);

                    var compId = context.PositionalArgs[2];
                    var title = context.GetOptionValue("title") ?? (context.PositionalArgs.Count >= 4 ? context.PositionalArgs[3] : null);
                    if (string.IsNullOrWhiteSpace(title))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Component rename requires a non-empty title (positional arg or --title).", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("rename-comp", workspace, Title: title, ComponentId: compId, EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "rm":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp rm <compId>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("rm-comp", workspace, ComponentId: context.PositionalArgs[2], EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "move":
                {
                    if (context.PositionalArgs.Count != 4 || !int.TryParse(context.PositionalArgs[3], out int targetIdx))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft comp move <compId> <0-based-index>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("move-comp", workspace, ComponentId: context.PositionalArgs[2], TargetIndex: targetIdx, EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec add <compId> <topic> [--qty n] [--subtype s] [--modes csv] [--notes s] [--raw text|-] [--file path] [--image path]", context.GlobalOptions.Json);

                    var compId = context.PositionalArgs[2];
                    var topic = context.PositionalArgs[3];

                    int qty = 1;
                    var rawQty = context.GetOptionValue("qty");
                    if (rawQty is not null && (!int.TryParse(rawQty, out qty) || qty is < 1 or > 50))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --qty '{rawQty}'. Expected integer 1..50.", context.GlobalOptions.Json);

                    var (contentMode, rawText, mdFile, imgPath, contentErr) = await ResolveContentOptionsAsync(context);
                    if (contentErr is not null) return contentErr.Value;

                    var hasModes = context.NamedOptions.ContainsKey("modes");
                    var modes = hasModes ? ParseModes(context.GetOptionValues("modes")) : null;

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Op: "add-spec",
                                WorkspacePath: workspace,
                                ComponentId: compId,
                                Topic: topic,
                                Quantity: qty,
                                Subtype: context.GetOptionValue("subtype"),
                                HasSubtype: context.NamedOptions.ContainsKey("subtype"),
                                Notes: context.GetOptionValue("notes"),
                                HasNotes: context.NamedOptions.ContainsKey("notes"),
                                Modes: modes,
                                HasModes: hasModes,
                                ContentMode: contentMode,
                                RawText: rawText,
                                MarkdownFilePath: mdFile,
                                ImagePath: imgPath,
                                Caption: context.GetOptionValue("caption"),
                                AltText: context.GetOptionValue("alt"),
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
                                Op: "update-spec",
                                WorkspacePath: workspace,
                                ComponentId: context.PositionalArgs[2],
                                SpecId: context.PositionalArgs[3],
                                Subtype: context.GetOptionValue("subtype"),
                                HasSubtype: context.NamedOptions.ContainsKey("subtype"),
                                Notes: context.GetOptionValue("notes"),
                                HasNotes: context.NamedOptions.ContainsKey("notes"),
                                Modes: modes,
                                HasModes: hasModes,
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
                            new MutateDraftCommand("rm-spec", workspace, ComponentId: context.PositionalArgs[2], SpecId: context.PositionalArgs[3], EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "move":
                {
                    if (context.PositionalArgs.Count != 5 || !int.TryParse(context.PositionalArgs[4], out int targetIdx))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec move <compId> <specId> <0-based-index>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("move-spec", workspace, ComponentId: context.PositionalArgs[2], SpecId: context.PositionalArgs[3], TargetIndex: targetIdx, EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
                            context.CancellationToken));
                }

                case "clone":
                {
                    if (context.PositionalArgs.Count != 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec clone <compId> <specId>", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand("clone-spec", workspace, ComponentId: context.PositionalArgs[2], SpecId: context.PositionalArgs[3], EmitSignal: emitSignal, SignalDirectory: signalDir, Source: source, SuppressSignal: suppressSignal),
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
                                Op: "move-spec-to",
                                WorkspacePath: workspace,
                                ComponentId: context.PositionalArgs[2],
                                SpecId: context.PositionalArgs[3],
                                TargetComponentId: context.PositionalArgs[4],
                                TargetIndex: targetIdx,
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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby draft spec set-content <compId> <specId> [--clear | --raw text|- | --file path | --image path [--raw text|-] [--caption c] [--alt a]]", context.GlobalOptions.Json);

                    var (contentMode, rawText, mdFile, imgPath, contentErr) = await ResolveContentOptionsAsync(context);
                    if (contentErr is not null) return contentErr.Value;
                    if (!contentMode.HasValue)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Specify --clear, --raw <text|->, --file <path>, or --image <path>.", context.GlobalOptions.Json);

                    return await FinishMutateAsync(
                        context,
                        mutateHandler.HandleAsync(
                            new MutateDraftCommand(
                                Op: "set-content",
                                WorkspacePath: workspace,
                                ComponentId: context.PositionalArgs[2],
                                SpecId: context.PositionalArgs[3],
                                ContentMode: contentMode.Value,
                                RawText: rawText,
                                MarkdownFilePath: mdFile,
                                ImagePath: imgPath,
                                Caption: context.GetOptionValue("caption"),
                                AltText: context.GetOptionValue("alt"),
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

        private static async Task<(BlueprintContentMode? Mode, string? RawText, string? MdFile, string? ImagePath, int? ErrorExit)> ResolveContentOptionsAsync(
            CliInvocationContext context)
        {
            bool hasClear = context.HasFlag("clear");
            bool hasRaw = context.NamedOptions.ContainsKey("raw");
            bool hasFile = context.NamedOptions.ContainsKey("file");
            bool hasImage = context.NamedOptions.ContainsKey("image");
            bool hasPositionalDash = context.PositionalArgs.Count == 5 && string.Equals(context.PositionalArgs[4], "-", StringComparison.Ordinal);

            if (hasClear)
            {
                if (hasRaw || hasFile || hasImage || hasPositionalDash)
                {
                    int err = CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--clear' cannot be combined with '--raw', '--file', or '--image'.", context.GlobalOptions.Json);
                    return (null, null, null, null, err);
                }
                return (BlueprintContentMode.None, null, null, null, null);
            }

            if (hasFile && (hasImage || hasRaw || hasPositionalDash))
            {
                int err = CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--file' cannot be combined with '--image' or '--raw'.", context.GlobalOptions.Json);
                return (null, null, null, null, err);
            }

            string? rawText = null;
            if (hasRaw)
            {
                var rawOpt = context.GetOptionValue("raw") ?? string.Empty;
                rawText = string.Equals(rawOpt, "-", StringComparison.Ordinal)
                    ? (await context.Console.In.ReadToEndAsync(context.CancellationToken)).TrimStart('\uFEFF')
                    : rawOpt;
            }
            else if (hasPositionalDash)
            {
                rawText = (await context.Console.In.ReadToEndAsync(context.CancellationToken)).TrimStart('\uFEFF');
            }

            if (hasImage)
            {
                // ImageFile mode preserves optional --raw text alongside --image, --caption, --alt
                return (BlueprintContentMode.ImageFile, rawText, null, context.GetOptionValue("image"), null);
            }

            if (hasFile)
            {
                return (BlueprintContentMode.MarkdownFile, null, context.GetOptionValue("file"), null, null);
            }

            if (hasRaw || hasPositionalDash)
            {
                return (BlueprintContentMode.RawText, rawText ?? string.Empty, null, null, null);
            }

            return (null, null, null, null, null);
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

            if (context.GlobalOptions.Json && context.GlobalOptions.Quiet)
            {
                var r = result.Value;
                CliCommandHelpers.WriteOutput(
                    context,
                    new { op = r.Op, summary = r.Summary, targetComponentId = r.TargetComponentId, targetSpecId = r.TargetSpecId },
                    r.Summary);
                return ExitCodes.Success;
            }

            CliCommandHelpers.WriteOutput(context, result.Value, result.Value.Summary);
            return ExitCodes.Success;
        }

        private static string FormatGetDraft(GetDraftResponse res)
        {
            var d = res.Draft;
            var sb = new StringBuilder();
            sb.AppendLine($"Draft: {d.Title ?? "Study Module"} [{d.Container}, {d.WorkflowMode}]");
            sb.AppendLine($"Workspace: {res.WorkspacePath}");
            foreach (var comp in d.Components ?? [])
                sb.AppendLine($"  - {comp.Id} [{comp.Kind}] \"{comp.Title}\" ({comp.OrderedItems?.Count ?? 0} spec(s))");
            return sb.ToString().TrimEnd();
        }
    }
}
