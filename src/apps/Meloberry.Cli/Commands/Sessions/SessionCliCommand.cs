using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Cli.Commands;

public sealed class SessionCliCommand : CliCommand
{
    private const string UsageText =
        "session <list|create|info|update|rm|save|export-ir|checkout|census|taxonomy|preset> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearableDesc = new(StringComparer.OrdinalIgnoreCase) { "desc" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "session list [--limit 10] [--all]",
                Description: "Lists recent (or all) managed study sessions.",
                OptionsHelp:
                [
                    "--limit <n>   Maximum recent sessions to return (default 10, range 1..500).",
                    "--all         List all sessions instead of only recent ones."
                ],
                Examples: ["mby session list --json", "mby session list --limit 25 --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "limit" },
                MutuallyExclusiveOptions: [new OptionExclusion("limit", "all", "Cannot specify both '--limit' and '--all' together.")]),
            ["create"] = new(
                Usage: "session create --subject <name> --topic <name> [--title text] [--desc text] [--preset id]",
                Description: "Creates a new managed study session with required Subject and Topic taxonomy.",
                OptionsHelp:
                [
                    "--subject <name>  Required Subject name (run 'mby session taxonomy --json' first to reuse canonical names).",
                    "--topic <name>    Required Subject-scoped Topic name.",
                    "--title <text>    Session display title.",
                    "--desc <text>     Session description.",
                    "--preset <id>     Optional starter workflow preset ID (inspect via 'mby session preset list')."
                ],
                Examples: ["mby session create --subject \"Cardiology\" --topic \"Cardiac Cycle\" --title \"Systole & Diastole\" --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "topic", "title", "desc", "preset" }),
            ["info"] = new(
                Usage: "session info [sessionId]",
                Description: "Inspects session metadata, health diagnostics, pending spec count, and linked uploads.",
                Examples: ["mby session info Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["update"] = new(
                Usage: "session update [sessionId] [--title text] [--desc text] [--subject name] [--topic name]",
                Description: "Updates a managed session's title, description, or taxonomy (at least one option required).",
                OptionsHelp:
                [
                    "--title <text>    Updated session title.",
                    "--desc <text>     Updated description (pass empty string to clear).",
                    "--subject <name>  Updated Subject name.",
                    "--topic <name>    Updated Topic name."
                ],
                Examples: ["mby session update Session_2026... --title \"Renal Physiology\" --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "title", "desc", "subject", "topic" }),
            ["rm"] = new(
                Usage: "session rm <sessionId>",
                Description: "Deletes a managed session and unlinks its attached media.",
                Examples: ["mby session rm Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["save"] = new(
                Usage: "session save <session.json|-> [--session id] [--attach-source <file>...]",
                Description: "Validates and saves session.json into the managed session library (updates in place when --session or a linked workbench is present, or creates a new session).",
                OptionsHelp:
                [
                    "--session <id>         Target managed session ID to overwrite in place (defaults to checked-out session if linked).",
                    "--attach-source <file> Attach a source file to this session (repeatable)."
                ],
                Examples:
                [
                    "mby session save ./session.json --json",
                    "mby session save ./session.json --session Session_2026... --attach-source ./chapter.pdf --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session", "attach-source" },
                RepeatableValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "attach-source" }),
            ["export-ir"] = new(
                Usage: "session export-ir [sessionId] [-o, --out <file>] [--force]",
                Description: "Exports a saved session to session.json (writes to -o file or stdout).",
                OptionsHelp:
                [
                    "-o, --out <file>  Destination session.json file path.",
                    "--force           Overwrite an existing output file."
                ],
                Examples: ["mby session export-ir Session_2026... -o ./session.json --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out" }),
            ["checkout"] = new(
                Usage: "session checkout [sessionId] -o, --out <folder> [--no-uploads] [--no-session-json] [--metadata-only] [--force]",
                Description: "Creates an authoring workbench folder linked to a managed session (or exports metadata + session.json only with --metadata-only).",
                OptionsHelp:
                [
                    "-o, --out <folder>  Destination workbench or export directory (required).",
                    "--no-uploads        Skip copying attached source files.",
                    "--no-session-json   Skip writing ./session.json during full workbench checkout.",
                    "--metadata-only     Export session-metadata.json + session.json (and uploads unless --no-uploads) without AGENTS.md/docs.",
                    "--force             Overwrite existing session.json or AGENTS.md files."
                ],
                Examples:
                [
                    "mby session checkout Session_2026... -o ./agent-work --json",
                    "mby session checkout Session_2026... -o ./exported_meta --metadata-only --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-uploads", "no-session-json", "metadata-only", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out" }),
            ["census"] = new(
                Usage: "session census [sessionId|addr]",
                Description: "Computes structural and content-spec census counts for a persisted study session or sub-entity (#c1, #c1.b1, #c1.q1, #<refKey>).",
                Examples:
                [
                    "mby session census Session_2026... --json",
                    "mby session census Session_2026...#c1 --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["taxonomy"] = new(
                Usage: "session taxonomy [--subject name] [--status active|orphaned]",
                Description: "Lists canonical Subjects and Subject-scoped Topics with active session counts.",
                OptionsHelp:
                [
                    "--subject <name>           Filter to a specific Subject name.",
                    "--status <active|orphaned> Filter by Active or Orphaned status."
                ],
                Examples: ["mby session taxonomy --json", "mby session taxonomy --subject \"Cardiology\" --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "status" },
                MaxArgs: 0),
            ["preset"] = new(
                Usage: "session preset <list|show> [presetId]",
                Description: "Inspects built-in and custom starter workflow presets (pass --preset <id> to 'mby session create').",
                Examples:
                [
                    "mby session preset list --json",
                    "mby session preset show session-standard-study --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["preset list"] = new(
                Usage: "session preset list",
                Description: "Lists built-in and custom workflow presets (compact metadata unless --verbose).",
                Examples: ["mby session preset list --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MaxArgs: 0),
            ["preset show"] = new(
                Usage: "session preset show <presetId>",
                Description: "Prints the full component/spec blueprint for a single preset.",
                Examples: ["mby session preset show session-standard-study --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MinArgs: 1,
                MaxArgs: 1)
        };

    public SessionCliCommand()
        : base(new CommandDescriptor(
            Verb: "session",
            Usage: UsageText,
            Description: "Manages study sessions, session.json save/export, agent workbenches, content census, Subject/Topic taxonomy, and starter presets.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Prerequisites: "Pass a positional [sessionId], or omit it inside a checked-out workbench folder.",
            OptionsHelp:
            [
                "--limit <n>            Maximum recent sessions to show on 'session list' (default 10, range 1..500).",
                "--all                  List all sessions instead of only recent ones.",
                "--subject <name>       Subject name for 'create', 'update', or 'taxonomy'.",
                "--topic <name>         Subject-scoped Topic name for 'create' or 'update'.",
                "--title <text>         Session title for 'create' or 'update'.",
                "--desc <text>          Session description for 'create' or 'update'.",
                "--preset <id>          Starter preset ID for 'create' (inspect via 'session preset list').",
                "--session <id>         Target managed session ID for 'save'.",
                "--attach-source <file> Attach source file(s) to the session during 'save' (repeatable).",
                "-o, --out <path>       Destination folder ('checkout') or file ('export-ir').",
                "--no-uploads           Skip copying attached source files during 'checkout'.",
                "--no-session-json      Skip writing ./session.json during 'checkout'.",
                "--metadata-only        Export metadata + session.json only (no AGENTS.md/docs) during 'checkout'.",
                "--status <state>       Filter 'taxonomy' by 'active' or 'orphaned'."
            ],
            Examples:
            [
                "mby session list --json",
                "mby session create --subject \"Cardiology\" --topic \"Cardiac Cycle\" --title \"Systole & Diastole\" --json",
                "mby session save ./session.json --json",
                "mby session export-ir Session_2026... -o ./session.json --json",
                "mby session checkout Session_2026... -o ./agent-work --json",
                "mby session taxonomy --json",
                "mby session preset list --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        IWorkspaceRepository workspaceRepository,
        ManagedSessionResolver sessionResolver,
        IUploadVaultStore uploadVaultStore,
        CreateManagedSessionHandler createHandler,
        CheckoutAgentWorkbenchHandler checkoutHandler,
        PullSessionMetadataHandler pullHandler,
        ApplySpecHandler applySpecHandler,
        GetSessionCensusHandler censusHandler,
        ListPresetsHandler listPresetsHandler,
        ITaxonomyRegistryStore? taxonomyRegistryStore = null,
        DeleteManagedSessionHandler? deleteManagedSessionHandler = null) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            return sub switch
            {
                "list" => await HandleListAsync(context),
                "create" => await HandleCreateAsync(context),
                "info" => await HandleInfoAsync(context),
                "update" => await HandleUpdateAsync(context),
                "rm" => await HandleRemoveAsync(context),
                "save" => await HandleSaveAsync(context),
                "export-ir" => await HandleExportIrAsync(context),
                "checkout" => await HandleCheckoutAsync(context),
                "census" => await HandleCensusAsync(context),
                "taxonomy" => await HandleTaxonomyAsync(context),
                "preset" => await HandlePresetAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown session subcommand '{sub}'. Use 'list', 'create', 'info', 'update', 'rm', 'save', 'export-ir', 'checkout', 'census', 'taxonomy', or 'preset'.",
                    context.GlobalOptions.Json)
            };
        }

        private async Task<int> HandleListAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session list [--limit 10] [--all]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 10, out int limit, out int? limitErr))
                return limitErr!.Value;

            IReadOnlyList<WorkspaceListItem> sessions = context.HasFlag("all")
                ? await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, context.CancellationToken)
                : await workspaceRepository.ListRecentSessionsAsync(limit, context.CancellationToken);

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    count = sessions.Count,
                    sessionIds = sessions.Select(s => s.Id).ToList()
                }
                : new
                {
                    count = sessions.Count,
                    sessions
                };

            CliCommandHelpers.WriteOutput(context, payload, FormatSessionList(sessions));
            return ExitCodes.Success;
        }

        private async Task<int> HandleCreateAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session create --subject <name> --topic <name> [--title text] [--desc text] [--preset id]",
                    context.GlobalOptions.Json);

            var subject = context.GetOptionValue("subject");
            var topic = context.GetOptionValue("topic");
            if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(topic))
            {
                object? availableData = null;
                if (taxonomyRegistryStore is not null)
                {
                    var subjects = await taxonomyRegistryStore.ListTaxonomyAsync(cancellationToken: context.CancellationToken);
                    availableData = new
                    {
                        availableSubjects = subjects.Select(s => new
                        {
                            name = s.Name,
                            status = s.Status,
                            topics = s.Topics.Select(t => new { name = t.Name, status = t.Status }).ToList()
                        }).ToList()
                    };
                }

                return Result.Failure(new Error(
                    "Taxonomy.Required",
                    "Both '--subject <name>' and '--topic <name>' are required. Run 'mby session taxonomy --json' first to inspect existing canonical Subjects and Topics.",
                    ErrorType.Validation,
                    Hint: "Reuse an existing canonical Subject/Topic name or supply a new pair via --subject \"<Subject>\" --topic \"<Topic>\".",
                    Data: availableData)).ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            var res = await createHandler.HandleAsync(
                new CreateManagedSessionCommand(
                    Title: context.GetOptionValue("title"),
                    Description: context.GetOptionValue("desc"),
                    PresetId: context.GetOptionValue("preset"),
                    Subject: subject,
                    Topic: topic),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = res.Value;
            object payload = context.GlobalOptions.Verbose
                ? r
                : new
                {
                    r.SessionId,
                    title = r.Session.Title,
                    subject = r.Session.Subject,
                    topic = r.Session.Topic,
                    r.StorageDirectory,
                    componentCount = r.Session.Components?.Count ?? 0,
                    specCount = r.Session.Components?.Sum(c => c.OrderedItems?.Count ?? 0) ?? 0,
                    pendingSpecCount = r.Session.PendingSpecCount
                };
            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Created session {r.SessionId} ({r.Session.Title ?? "Untitled"}) [{r.Session.Subject} / {r.Session.Topic}] at {r.StorageDirectory}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleInfoAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session info [sessionId]", context.GlobalOptions.Json);

            var explicitId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(explicitId, workingDirectory: null, context.CancellationToken);
            if (!resolvedRes.IsSuccess)
                return resolvedRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var sessionId = resolvedRes.Value.SessionId;
            var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken);
            if (entry is null)
                return Result.Failure(SessionErrors.NotFound(sessionId)).ToExitCode(context.Console, context.GlobalOptions.Json);

            string? diagnosticError = entry.LastError;
            if (!Directory.Exists(entry.StorageDirectory))
            {
                diagnosticError = $"Session storage directory '{entry.StorageDirectory}' is missing on disk.";
            }
            else if (string.Equals(entry.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                var diagRes = await workspaceRepository.FindSessionWithDiagnosticsAsync(sessionId, context.CancellationToken);
                if (!diagRes.IsSuccess)
                {
                    diagnosticError = diagRes.Error!.Description;
                    entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken) ?? entry;
                }
            }

            var uploads = await uploadVaultStore.ListSessionUploadsAsync(sessionId, context.CancellationToken);
            object payload;
            if (context.GlobalOptions.Quiet)
            {
                payload = new
                {
                    sessionId = entry.Id,
                    title = entry.Title,
                    status = entry.Status,
                    entry.ArticleCount,
                    entry.QuestionCount,
                    entry.PendingSpecCount,
                    uploadCount = uploads.Count,
                    diagnosticError
                };
            }
            else if (context.GlobalOptions.Verbose)
            {
                payload = new
                {
                    sessionId = entry.Id,
                    session = entry,
                    diagnosticError,
                    uploads
                };
            }
            else
            {
                payload = new
                {
                    sessionId = entry.Id,
                    session = entry,
                    diagnosticError,
                    uploadCount = uploads.Count,
                    uploads = uploads.Select(u => new
                    {
                        u.AssetAlias,
                        sha256Prefix = u.Sha256[..Math.Min(12, u.Sha256.Length)],
                        u.DisplayName,
                        u.Role,
                        u.MediaKind,
                        u.ByteLength
                    }).ToList()
                };
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Session {entry.Id} ({entry.Title ?? "(untitled)"})");
            sb.AppendLine($"  Status: {entry.Status}{(entry.PendingSpecCount > 0 ? $" ({entry.PendingSpecCount} incomplete)" : string.Empty)}{(entry.IsActiveInGui ? " [open in Studio]" : string.Empty)}");
            sb.AppendLine($"  Storage: {entry.StorageDirectory}");
            sb.AppendLine($"  Articles: {entry.ArticleCount}, Questions: {entry.QuestionCount}, Pending: {entry.PendingSpecCount}, Uploads: {uploads.Count}");
            if (!string.IsNullOrWhiteSpace(diagnosticError))
                sb.AppendLine($"  Error: {diagnosticError}");

            CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleUpdateAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session update [sessionId] [--title text] [--desc text] [--subject name] [--topic name]", context.GlobalOptions.Json);

            bool hasTitle = context.NamedOptions.ContainsKey("title");
            bool hasDesc = context.NamedOptions.ContainsKey("desc");
            bool hasSubject = context.NamedOptions.ContainsKey("subject");
            bool hasTopic = context.NamedOptions.ContainsKey("topic");
            if (!hasTitle && !hasDesc && !hasSubject && !hasTopic)
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Specify at least one of '--title', '--desc', '--subject', or '--topic' for 'session update'.",
                    context.GlobalOptions.Json);
            }

            var title = hasTitle ? context.GetOptionValue("title") : null;
            if (hasTitle && string.IsNullOrWhiteSpace(title))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--title' cannot be empty or whitespace.", context.GlobalOptions.Json);

            var explicitId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(explicitId, workingDirectory: null, context.CancellationToken);
            if (!resolvedRes.IsSuccess)
                return resolvedRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var updateRes = await workspaceRepository.UpdateSessionMetadataAsync(
                resolvedRes.Value.SessionId,
                title: title,
                description: hasDesc ? context.GetOptionValue("desc") : null,
                hasDescription: hasDesc,
                subject: hasSubject ? context.GetOptionValue("subject") : null,
                topic: hasTopic ? context.GetOptionValue("topic") : null,
                cancellationToken: context.CancellationToken);
            if (!updateRes.IsSuccess)
                return updateRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var payload = new
            {
                sessionId = updateRes.Value.Id,
                session = updateRes.Value
            };
            CliCommandHelpers.WriteOutput(context, payload, $"Updated {updateRes.Value.Id} -> \"{updateRes.Value.Title}\" [{updateRes.Value.Subject} / {updateRes.Value.Topic}]");
            return ExitCodes.Success;
        }

        private async Task<int> HandleRemoveAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session rm <sessionId>", context.GlobalOptions.Json);

            var rawSessionId = context.PositionalArgs[1];
            if (string.IsNullOrWhiteSpace(rawSessionId))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Specify the exact <sessionId> to remove: 'mby session rm <sessionId>'.", context.GlobalOptions.Json);

            var idCheck = SessionIdValidator.Validate(rawSessionId);
            if (!idCheck.IsSuccess)
                return Result.Failure(idCheck.Error!).ToExitCode(context.Console, context.GlobalOptions.Json);

            var sessionId = idCheck.Value;
            if (deleteManagedSessionHandler is not null)
            {
                var delRes = await deleteManagedSessionHandler.HandleAsync(sessionId, context.CancellationToken);
                if (!delRes.IsSuccess)
                    return delRes.ToExitCode(context.Console, context.GlobalOptions.Json);
            }
            else
            {
                var existing = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken);
                if (existing is null)
                    return Result.Failure(SessionErrors.NotFound(sessionId)).ToExitCode(context.Console, context.GlobalOptions.Json);

                await workspaceRepository.DeleteSessionAsync(sessionId, context.CancellationToken);
            }
            var payload = new { deleted = true, sessionId };
            CliCommandHelpers.WriteOutput(context, payload, $"Removed session {sessionId} and unlinked Vault uploads.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleSaveAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session save <session.json|-> [--session id] [--attach-source <file>...]", context.GlobalOptions.Json);

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
            if (errExit is not null) return errExit.Value;

            var explicitSessionId = context.GetTrimmedOptionValue("session") ?? sessionResolver.TryReadPointerSessionId();
            var attachSources = context.GetOptionValues("attach-source");

            var res = await applySpecHandler.HandleAsync(
                new ApplySpecCommand(
                    JsonFilePath: filePath,
                    InlineJson: inlineJson,
                    WorkingDirectory: null,
                    DryRun: false,
                    BuildOutDir: null,
                    Quiet: context.GlobalOptions.Quiet,
                    Verbose: context.GlobalOptions.Verbose,
                    Ephemeral: false,
                    ExistingSessionId: explicitSessionId,
                    AttachSourcePaths: attachSources.Count > 0 ? attachSources : null,
                    FailOnLintErrors: true),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    sessionId = v.TargetId,
                    v.CreatedWorkspace,
                    v.StorageDirectory,
                    componentCount = v.Components?.Count ?? 0,
                    lintClean = v.Lint?.IsClean
                }
                : v;

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                v.CreatedWorkspace
                    ? $"Saved new session {v.TargetId} at '{v.StorageDirectory}'."
                    : $"Saved session {v.TargetId} in place at '{v.StorageDirectory}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleExportIrAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session export-ir [sessionId] [-o, --out <file>]", context.GlobalOptions.Json);

            var explicitId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(explicitId, workingDirectory: null, context.CancellationToken);
            if (!resolvedRes.IsSuccess)
                return resolvedRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var sessionId = resolvedRes.Value.SessionId;
            var doc = await workspaceRepository.LoadSessionDocumentAsync(sessionId, context.CancellationToken);
            if (doc is null)
                return Result.Failure(SessionErrors.NotFound(sessionId)).ToExitCode(context.Console, context.GlobalOptions.Json);

            var irJson = WorkspaceIrProjector.ProjectSessionToIrJson(doc.Session, doc.PendingSpecs);
            var outFile = context.GetTrimmedOptionValue("out");
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                var fullOut = Path.GetFullPath(outFile);
                if (Directory.Exists(fullOut))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidPath", $"Expected a file path for '-o / --out', but '{outFile}' is a directory.", context.GlobalOptions.Json);

                if (!context.HasFlag("force") && File.Exists(fullOut))
                {
                    return Result.Failure(new Error(
                        "File.AlreadyExists",
                        $"Output file '{fullOut}' already exists.",
                        ErrorType.Validation,
                        Hint: "Pass '--force' to overwrite existing files.")).ToExitCode(context.Console, context.GlobalOptions.Json);
                }

                var parent = Path.GetDirectoryName(fullOut);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                await File.WriteAllTextAsync(fullOut, irJson, new UTF8Encoding(false), context.CancellationToken);

                int exportedAssetCount = 0;
                if (!string.IsNullOrWhiteSpace(parent) && !string.IsNullOrWhiteSpace(doc.StorageDirectory))
                {
                    var referencedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var rel in WorkspaceAssetCollector.CollectSessionAssets(doc.Session))
                    {
                        var norm = PathConfinement.NormalizeRelativeAssetPath(rel);
                        if (!string.IsNullOrWhiteSpace(norm))
                            referencedAssets.Add(norm);
                    }
                    foreach (var pending in doc.PendingSpecs)
                    {
                        if (!string.IsNullOrWhiteSpace(pending.RawDataJson))
                        {
                            var pendingRefs = new List<string>();
                            MarkdownAssetReferenceExtractor.ExtractAssetPathsFromJsonText(pending.RawDataJson, pendingRefs);
                            foreach (var rel in pendingRefs)
                            {
                                var norm = PathConfinement.NormalizeRelativeAssetPath(rel);
                                if (!string.IsNullOrWhiteSpace(norm))
                                    referencedAssets.Add(norm);
                            }
                        }
                    }

                    foreach (var rel in referencedAssets)
                    {
                        if (!PathConfinement.TryResolveInside(doc.StorageDirectory, rel, out var srcAsset) || !File.Exists(srcAsset))
                            continue;
                        if (!PathConfinement.TryResolveInside(parent, rel, out var dstAsset))
                            continue;
                        if (string.Equals(srcAsset, dstAsset, StringComparison.OrdinalIgnoreCase))
                            continue;
                        var dstAssetDir = Path.GetDirectoryName(dstAsset);
                        if (!string.IsNullOrWhiteSpace(dstAssetDir))
                            Directory.CreateDirectory(dstAssetDir);
                        File.Copy(srcAsset, dstAsset, overwrite: true);
                        exportedAssetCount++;
                    }
                }

                var payload = new
                {
                    sessionId = doc.Session.Id,
                    outputPath = fullOut,
                    componentCount = doc.Session.Components.Count,
                    pendingSpecCount = doc.PendingSpecs.Count,
                    exportedAssetCount
                };
                CliCommandHelpers.WriteOutput(context, payload, $"Exported canonical IR for {doc.Session.Id} to '{fullOut}'.");
                return ExitCodes.Success;
            }

            if (context.GlobalOptions.Json)
            {
                using var parsed = System.Text.Json.JsonDocument.Parse(irJson);
                CliCommandHelpers.WriteOutput(context, new
                {
                    sessionId = doc.Session.Id,
                    pendingSpecCount = doc.PendingSpecs.Count,
                    session = parsed.RootElement.Clone()
                }, irJson);
            }
            else
            {
                context.Console.Out.WriteLine(irJson);
            }
            return ExitCodes.Success;
        }

        private Task<int> HandleCheckoutAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session checkout [sessionId] -o, --out <folder> [--no-uploads] [--no-session-json] [--metadata-only]",
                    context.GlobalOptions.Json));

            var targetDir = context.GetOptionValue("out");
            if (string.IsNullOrWhiteSpace(targetDir))
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Option '-o, --out <folder>' is required for 'session checkout'.",
                    context.GlobalOptions.Json));

            var explicitId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            bool copyUploads = !context.HasFlag("no-uploads");
            bool force = context.HasFlag("force");

            if (context.HasFlag("metadata-only"))
            {
                return CliCommandHelpers.FinishAsync(
                    context,
                    pullHandler.HandleAsync(
                        new PullSessionMetadataCommand(
                            SessionId: explicitId,
                            OutputDirectory: targetDir,
                            IncludeUploads: copyUploads,
                            Force: force,
                            CopySessionJson: !context.HasFlag("no-session-json")),
                        context.CancellationToken),
                    r => $"Exported {r.SessionId} metadata to {r.OutputDirectory} ({r.CopiedUploadCount} upload(s)).");
            }

            return CliCommandHelpers.FinishAsync(
                context,
                checkoutHandler.HandleAsync(
                    new CheckoutAgentWorkbenchCommand(
                        SessionId: explicitId,
                        TargetDirectory: targetDir,
                        CopyUploads: copyUploads,
                        CopySessionJson: !context.HasFlag("no-session-json"),
                        Force: force),
                    context.CancellationToken),
                r => $"Checked out {r.SessionId} workbench to {r.TargetDirectory} ({r.ExportedFiles.Count} doc file(s), {r.CopiedUploadCount} upload(s)).");
        }

        private async Task<int> HandleCensusAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session census [sessionId|addr]", context.GlobalOptions.Json);

            var targetAddr = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            if (string.IsNullOrWhiteSpace(targetAddr))
            {
                var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(null, workingDirectory: null, context.CancellationToken);
                if (!resolvedRes.IsSuccess)
                    return resolvedRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                targetAddr = resolvedRes.Value.SessionId;
            }

            var res = await censusHandler.HandleAsync(new GetSessionCensusQuery(targetAddr), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    r.SessionId,
                    r.Title,
                    r.Census.ArticleCount,
                    r.Census.QuizCount,
                    r.Census.BlockCount,
                    r.Census.QuestionCount,
                    r.Census.UniqueAssetCount
                }
                : r;
            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Census {r.SessionId} ({r.Title}): {r.Census.ArticleCount} article(s) ({r.Census.BlockCount} block(s)), {r.Census.QuizCount} quiz(zes) ({r.Census.QuestionCount} question(s)), {r.Census.UniqueAssetCount} asset(s).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleTaxonomyAsync(CliInvocationContext context)
        {
            if (taxonomyRegistryStore is null)
            {
                return CliResultExtensions.WriteFailureError(
                    context.Console,
                    "Taxonomy.Unavailable",
                    "Taxonomy registry store is not configured.",
                    context.GlobalOptions.Json);
            }

            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session taxonomy [--subject name] [--status active|orphaned]", context.GlobalOptions.Json);

            var rawStatus = context.GetTrimmedOptionValue("status");
            string? normalizedStatus = null;
            if (!string.IsNullOrWhiteSpace(rawStatus))
            {
                if (rawStatus.Equals("active", StringComparison.OrdinalIgnoreCase))
                    normalizedStatus = TaxonomyStatus.Active;
                else if (rawStatus.Equals("orphaned", StringComparison.OrdinalIgnoreCase))
                    normalizedStatus = TaxonomyStatus.Orphaned;
                else
                    return CliResultExtensions.WriteValidationError(context.Console, "Taxonomy.InvalidStatus", $"Invalid --status '{rawStatus}'. Use 'active' or 'orphaned'.", context.GlobalOptions.Json);
            }

            var subjects = await taxonomyRegistryStore.ListTaxonomyAsync(
                subjectFilter: context.GetTrimmedOptionValue("subject"),
                statusFilter: normalizedStatus,
                cancellationToken: context.CancellationToken);

            int totalTopics = subjects.Sum(s => s.Topics.Count);
            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    subjectCount = subjects.Count,
                    topicCount = totalTopics,
                    subjects = subjects.Select(s => new
                    {
                        s.Name,
                        s.Status,
                        topics = s.Topics.Select(t => t.Name).ToList()
                    }).ToList()
                }
                : new
                {
                    subjectCount = subjects.Count,
                    topicCount = totalTopics,
                    subjects
                };

            var sb = new StringBuilder();
            if (subjects.Count == 0)
            {
                sb.Append("No taxonomy entries found.");
            }
            else
            {
                foreach (var s in subjects)
                {
                    sb.AppendLine($"{s.Name} [{s.Status}] ({s.ActiveSessionCount} session(s))");
                    foreach (var t in s.Topics)
                        sb.AppendLine($"  - {t.Name} [{t.Status}] ({t.ActiveSessionCount} session(s))");
                }
            }

            CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandlePresetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session preset <list|show> [presetId]", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            switch (action)
            {
                case "list":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby session preset list", context.GlobalOptions.Json);

                    var listRes = await listPresetsHandler.HandleAsync(context.CancellationToken);
                    if (!listRes.IsSuccess)
                        return listRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    object payload = context.GlobalOptions.Verbose
                        ? listRes.Value
                        : context.GlobalOptions.Quiet
                            ? new
                            {
                                count = listRes.Value.Presets.Count,
                                presetIds = listRes.Value.Presets.Select(p => p.Id).ToList()
                            }
                            : new
                            {
                                presets = listRes.Value.Presets.Select(p =>
                                {
                                    var comps = p.Components ?? [];
                                    var topics = comps
                                        .SelectMany(c => c.OrderedItems ?? [])
                                        .Select(i => i.Topic)
                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                        .ToList();
                                    return new
                                    {
                                        p.Id,
                                        p.Name,
                                        p.Description,
                                        p.IsBuiltIn,
                                        componentCount = comps.Count,
                                        specCount = comps.Sum(c => c.OrderedItems?.Count ?? 0),
                                        topics
                                    };
                                }).ToList()
                            };
                    CliCommandHelpers.WriteOutput(context, payload, FormatPresetList(listRes.Value));
                    return ExitCodes.Success;
                }

                case "show":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby session preset show <presetId>", context.GlobalOptions.Json);

                    var listRes = await listPresetsHandler.HandleAsync(context.CancellationToken);
                    if (!listRes.IsSuccess)
                        return listRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var targetId = context.PositionalArgs[2].Trim();
                    var preset = listRes.Value.Presets.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase));
                    if (preset is null)
                        return CliResultExtensions.WriteNotFoundError(context.Console, "Preset.NotFound", $"Preset '{targetId}' was not found.", context.GlobalOptions.Json);

                    CliCommandHelpers.WriteOutput(context, preset, FormatPresetShow(preset));
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown preset subcommand '{action}'. Use 'list' or 'show'.",
                        context.GlobalOptions.Json);
            }
        }

        private static string FormatPresetList(ListPresetsResponse res)
        {
            var sb = new StringBuilder();
            foreach (var p in res.Presets)
                sb.AppendLine($"{p.Id} | {(p.IsBuiltIn ? "built-in" : "custom")} | {p.Name}");
            return sb.ToString().TrimEnd();
        }

        private static string FormatPresetShow(WorkflowPreset p)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{p.Name} ({p.Id}) [{(p.IsBuiltIn ? "built-in" : "custom")}]");
            if (!string.IsNullOrWhiteSpace(p.Description))
                sb.AppendLine($"  {p.Description}");
            foreach (var comp in p.Components ?? [])
                sb.AppendLine($"  - {comp.Id} [{comp.Kind}] \"{comp.Title}\" ({comp.OrderedItems?.Count ?? 0} spec(s))");
            return sb.ToString().TrimEnd();
        }

        private static string FormatSessionList(IReadOnlyList<WorkspaceListItem> sessions)
        {
            if (sessions.Count == 0)
                return "No managed sessions found. Create one with 'mby session create --subject \"<Subject>\" --topic \"<Topic>\" --title \"<Title>\"' or 'mby session save ./session.json'.";

            var sb = new StringBuilder();
            foreach (var s in sessions)
            {
                var pendingTag = s.PendingSpecCount > 0 ? $" | {s.PendingSpecCount} incomplete" : string.Empty;
                var activeTag = s.IsActiveInGui ? " [Studio]" : string.Empty;
                sb.AppendLine($"{s.Id} | {s.Status}{pendingTag} | {s.Title ?? "(untitled)"} [{s.Subject} / {s.Topic}] | {s.ArticleCount}A/{s.QuestionCount}Q{activeTag}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
