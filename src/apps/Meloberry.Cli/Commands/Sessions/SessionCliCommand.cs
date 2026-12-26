using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class SessionCliCommand : CliCommand
{
    private const string UsageText =
        "session <list|create|info|rename|rm|checkout|pull|census> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearableDesc = new(StringComparer.OrdinalIgnoreCase) { "desc" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "session list [--limit 10] [--all]",
                Description: "Lists recent (or all) managed LocalAppData study sessions.",
                OptionsHelp:
                [
                    "--limit <n>   Maximum recent sessions to return (default 10, range 1..500).",
                    "--all         List all cataloged sessions instead of only recent ones."
                ],
                Examples: ["mby session list --json", "mby session list --limit 25 --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "limit" }),
            ["create"] = new(
                Usage: "session create --subject <name> --topic <name> [--title text] [--desc text] [--preset id]",
                Description: "Creates a new managed study session in LocalAppData with required Subject and Topic taxonomy.",
                OptionsHelp:
                [
                    "--subject <name>  Required Subject name (run 'mby taxonomy list --json' first to reuse canonical names).",
                    "--topic <name>    Required Subject-scoped Topic name.",
                    "--title <text>    Session display title.",
                    "--desc <text>     Session description.",
                    "--preset <id>     Optional starter workflow preset ID."
                ],
                Examples: ["mby session create --subject \"Cardiology\" --topic \"Cardiac Cycle\" --title \"Systole & Diastole\" --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "topic", "title", "desc", "preset" }),
            ["info"] = new(
                Usage: "session info [sessionId] [--session id]",
                Description: "Inspects session catalog metadata, health diagnostics, and linked uploads.",
                OptionsHelp: ["--session <id>  Explicit managed session ID (overrides .meloberry-session pointer)."],
                Examples: ["mby session info Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session" }),
            ["rename"] = new(
                Usage: "session rename [sessionId] --title <text> [--desc text] [--subject name] [--topic name] [--session id]",
                Description: "Renames a managed session (and updates its draft title, description, or taxonomy).",
                OptionsHelp:
                [
                    "--title <text>    New session title (required).",
                    "--desc <text>     Optional updated description.",
                    "--subject <name>  Optional updated Subject name.",
                    "--topic <name>    Optional updated Topic name.",
                    "--session <id>    Explicit managed session ID."
                ],
                Examples: ["mby session rename Session_2026... --title \"Renal Physiology\" --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "title", "desc", "subject", "topic", "session" }),
            ["rm"] = new(
                Usage: "session rm <sessionId>",
                Description: "Deletes a managed session and unlinks its Vault uploads.",
                Examples: ["mby session rm Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session" }),
            ["checkout"] = new(
                Usage: "session checkout [sessionId] -o, --out <folder> [--session id] [--no-uploads] [--no-draft]",
                Description: "Creates a disposable agent workbench folder linked via .meloberry-session.",
                OptionsHelp:
                [
                    "-o, --out <folder>  Destination workbench directory (required).",
                    "--session <id>      Explicit managed session ID.",
                    "--no-uploads        Skip copying read-only Vault uploads.",
                    "--no-draft          Skip writing session-draft.snapshot.json."
                ],
                Examples: ["mby session checkout Session_2026... -o ./agent-work --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-uploads", "no-draft" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out", "session" }),
            ["pull"] = new(
                Usage: "session pull [sessionId] -o, --out <dir> [--session id] [--uploads]",
                Description: "Exports session metadata (and optionally linked Vault uploads) to a directory.",
                OptionsHelp:
                [
                    "-o, --out <dir> Destination output directory (required).",
                    "--session <id>  Explicit managed session ID.",
                    "--uploads       Also copy linked Vault uploads into <out>/uploads/."
                ],
                Examples: ["mby session pull Session_2026... -o ./exported_meta --uploads --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "uploads" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out", "session" }),
            ["census"] = new(
                Usage: "session census [sessionId|addr] [--session id]",
                Description: "Computes structural and content-spec census counts for a persisted study session or sub-entity (#c1, #c1.b1, #c1.q1, #<refKey>).",
                OptionsHelp: ["--session <id>  Explicit managed session ID (overrides positional arg and .meloberry-session pointer)."],
                Examples:
                [
                    "mby session census Session_2026... --json",
                    "mby session census Session_2026...#c1 --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session" })
        };

    public SessionCliCommand()
        : base(new CommandDescriptor(
            Verb: "session",
            Usage: UsageText,
            Description: "Manages LocalAppData study sessions, disposable agent workbenches, metadata pulls, and content census.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Prerequisites: "Sessions live in <app-data>/sessions/<sessionId>. Use 'mby media' for Vault uploads, media library, unused asset hygiene, and image optimization.",
            OptionsHelp:
            [
                "--limit <n>        Maximum recent sessions to show on 'session list' (default 10, range 1..500).",
                "--all              List all cataloged sessions instead of only the most recent ones.",
                "--session <id>     Explicit managed session ID (overrides .meloberry-session pointer).",
                "--subject <name>   Required Subject name for 'session create' (optional on 'session rename').",
                "--topic <name>     Required Subject-scoped Topic name for 'session create' (optional on 'session rename').",
                "--title <text>     Session title for 'session create' or 'session rename'.",
                "--desc <text>      Session description for 'session create' or 'session rename'.",
                "--preset <id>      Starter preset ID for 'session create'.",
                "-o, --out <folder> Destination output/workbench directory for 'session checkout' or 'session pull'.",
                "--no-uploads       Skip copying read-only Vault uploads during 'session checkout'.",
                "--no-draft         Skip writing session-draft.snapshot.json during 'session checkout'.",
                "--uploads          Also materialize linked Vault uploads into <out>/uploads/ on 'session pull'."
            ],
            Examples:
            [
                "mby session list --json",
                "mby session create --subject \"Cardiology\" --topic \"Cardiac Cycle\" --title \"Systole & Diastole\" --json",
                "mby session checkout Session_2026... -o ./agent-work --json",
                "mby session pull Session_2026... -o ./exported_meta --uploads --json",
                "mby session census Session_2026... --json",
                "mby session rm Session_2026... --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        IWorkspaceRepository workspaceRepository,
        ManagedSessionResolver sessionResolver,
        IDraftRepository draftRepository,
        IUploadVaultStore uploadVaultStore,
        CreateManagedSessionHandler createHandler,
        CheckoutAgentWorkbenchHandler checkoutHandler,
        PullSessionMetadataHandler pullHandler,
        GetSessionCensusHandler censusHandler,
        ITaxonomyRegistryStore? taxonomyRegistryStore = null) : ICommandHandler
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
                "rename" => await HandleRenameAsync(context),
                "rm" => await HandleRemoveAsync(context),
                "checkout" => await HandleCheckoutAsync(context),
                "pull" => await HandlePullAsync(context),
                "census" => await HandleCensusAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown session subcommand '{sub}'. Use 'list', 'create', 'info', 'rename', 'rm', 'checkout', 'pull', or 'census' (media operations moved to 'mby media').",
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

                return Meloberry.Domain.Kernel.Result.Failure(new Meloberry.Domain.Kernel.Error(
                    "Taxonomy.Required",
                    "Both '--subject <name>' and '--topic <name>' are required. Run 'mby taxonomy list --json' first to inspect existing canonical Subjects and Topics.",
                    Meloberry.Domain.Kernel.ErrorType.Validation,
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
                    title = r.Draft.Title,
                    subject = r.Draft.Subject,
                    topic = r.Draft.Topic,
                    r.StorageDirectory,
                    componentCount = r.Draft.Components?.Count ?? 0,
                    specCount = r.Draft.Components?.Sum(c => c.OrderedItems?.Count ?? 0) ?? 0
                };
            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Created session {r.SessionId} ({r.Draft.Title ?? "Untitled"}) [{r.Draft.Subject} / {r.Draft.Topic}] at {r.StorageDirectory}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleInfoAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session info [sessionId] [--session id]", context.GlobalOptions.Json);

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);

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
            else if (string.Equals(entry.Status, "Ready", StringComparison.OrdinalIgnoreCase))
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
            sb.AppendLine($"  Status: {entry.Status}{(entry.IsActiveInGui ? " [open in Studio]" : string.Empty)}");
            sb.AppendLine($"  Storage: {entry.StorageDirectory}");
            sb.AppendLine($"  Articles: {entry.ArticleCount}, Questions: {entry.QuestionCount}, Uploads: {uploads.Count}");
            if (!string.IsNullOrWhiteSpace(diagnosticError))
                sb.AppendLine($"  Error: {diagnosticError}");

            CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleRenameAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session rename [sessionId] --title <text> [--desc text] [--session id]", context.GlobalOptions.Json);

            var title = context.GetOptionValue("title");
            if (string.IsNullOrWhiteSpace(title))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--title <text>' is required for 'session rename'.", context.GlobalOptions.Json);

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);

            var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(explicitId, workingDirectory: null, context.CancellationToken);
            if (!resolvedRes.IsSuccess)
                return resolvedRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var desc = context.GetOptionValue("desc");
            var hasDesc = context.NamedOptions.ContainsKey("desc");
            var subject = context.GetOptionValue("subject");
            var hasSubject = context.NamedOptions.ContainsKey("subject");
            var topic = context.GetOptionValue("topic");
            var hasTopic = context.NamedOptions.ContainsKey("topic");
            var renameRes = await workspaceRepository.RenameSessionAsync(
                resolvedRes.Value.SessionId,
                title,
                description: hasDesc ? desc : null,
                subject: hasSubject ? subject : null,
                topic: hasTopic ? topic : null,
                cancellationToken: context.CancellationToken);
            if (!renameRes.IsSuccess)
                return renameRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            if (Directory.Exists(renameRes.Value.StorageDirectory))
            {
                var draftRes = await draftRepository.LoadOrCreateDefaultAsync(renameRes.Value.StorageDirectory, context.CancellationToken);
                if (draftRes.IsSuccess)
                {
                    var patchRes = draftRes.Value.PatchMetadata(
                        title: title.Trim(),
                        hasTitle: true,
                        description: hasDesc ? desc : null,
                        hasDescription: hasDesc,
                        workflowMode: null,
                        usePdfExtraction: null,
                        allowPlaceholdersOnFinalize: null,
                        sourceText: null,
                        hasSourceText: false,
                        subject: hasSubject ? renameRes.Value.Subject : null,
                        hasSubject: hasSubject,
                        topic: hasTopic ? renameRes.Value.Topic : null,
                        hasTopic: hasTopic);
                    if (patchRes.IsSuccess)
                        await draftRepository.SaveAsync(renameRes.Value.StorageDirectory, draftRes.Value, context.CancellationToken);
                }
            }

            var renamePayload = new
            {
                sessionId = renameRes.Value.Id,
                session = renameRes.Value
            };
            CliCommandHelpers.WriteOutput(context, renamePayload, $"Renamed {renameRes.Value.Id} -> \"{renameRes.Value.Title}\"");
            return ExitCodes.Success;
        }

        private async Task<int> HandleRemoveAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session rm <sessionId>", context.GlobalOptions.Json);

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);
            if (string.IsNullOrWhiteSpace(explicitId))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Specify the exact <sessionId> to remove: 'mby session rm <sessionId>'.", context.GlobalOptions.Json);

            var sessionId = explicitId.Trim();
            var existing = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken);
            if (existing is null)
                return Result.Failure(SessionErrors.NotFound(sessionId)).ToExitCode(context.Console, context.GlobalOptions.Json);

            await workspaceRepository.DeleteSessionAsync(sessionId, context.CancellationToken);
            var payload = new { deleted = true, sessionId };
            CliCommandHelpers.WriteOutput(context, payload, $"Removed session {sessionId} and unlinked Vault uploads.");
            return ExitCodes.Success;
        }

        private Task<int> HandleCheckoutAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session checkout [sessionId] -o, --out <folder> [--session id] [--no-uploads] [--no-draft]",
                    context.GlobalOptions.Json));

            var targetDir = context.GetOptionValue("out");
            if (string.IsNullOrWhiteSpace(targetDir))
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Option '-o, --out <folder>' is required for 'session checkout'.",
                    context.GlobalOptions.Json));

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);

            return CliCommandHelpers.FinishAsync(
                context,
                checkoutHandler.HandleAsync(
                    new CheckoutAgentWorkbenchCommand(
                        SessionId: explicitId,
                        TargetDirectory: targetDir,
                        CopyUploads: !context.HasFlag("no-uploads"),
                        CopyDraftSnapshot: !context.HasFlag("no-draft")),
                    context.CancellationToken),
                r => $"Checked out {r.SessionId} workbench to {r.TargetDirectory} ({r.ExportedFiles.Count} doc file(s), {r.CopiedUploadCount} upload(s)).");
        }

        private Task<int> HandlePullAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session pull [sessionId] --out <dir> [--session id] [--uploads]",
                    context.GlobalOptions.Json));

            var outDir = context.GetOptionValue("out");
            if (string.IsNullOrWhiteSpace(outDir))
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Option '--out <dir>' is required for 'session pull'.",
                    context.GlobalOptions.Json));

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);

            return CliCommandHelpers.FinishAsync(
                context,
                pullHandler.HandleAsync(
                    new PullSessionMetadataCommand(
                        SessionId: explicitId,
                        OutputDirectory: outDir,
                        IncludeUploads: context.HasFlag("uploads")),
                    context.CancellationToken),
                r => $"Pulled {r.SessionId} metadata to {r.OutputDirectory} ({r.CopiedUploadCount} upload(s)).");
        }

        private async Task<int> HandleCensusAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session census [sessionId|addr] [--session id]", context.GlobalOptions.Json);

            var targetAddr = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);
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

        private static string FormatSessionList(IReadOnlyList<WorkspaceListItem> sessions)
        {
            if (sessions.Count == 0)
                return "No managed sessions found. Create one with 'mby session create --subject \"Subject\" --topic \"Topic\" --title \"My Study Session\"'.";

            var sb = new StringBuilder();
            sb.AppendLine($"Managed sessions ({sessions.Count}):");
            foreach (var s in sessions)
            {
                var title = string.IsNullOrWhiteSpace(s.Title) ? "(untitled)" : s.Title;
                var guiTag = s.IsActiveInGui ? " [open in Studio]" : string.Empty;
                var statusTag = string.Equals(s.Status, "Damaged", StringComparison.OrdinalIgnoreCase)
                    ? " [DAMAGED]"
                    : string.Equals(s.Status, "Draft", StringComparison.OrdinalIgnoreCase)
                        ? " [draft]"
                        : string.Empty;
                var taxTag = !string.IsNullOrWhiteSpace(s.Subject)
                    ? $"  [{s.Subject}{(string.IsNullOrWhiteSpace(s.Topic) ? string.Empty : $" / {s.Topic}")}]"
                    : string.Empty;
                sb.AppendLine($"  {s.Id}  {title}{taxTag}{guiTag}{statusTag}  ({s.ArticleCount} art, {s.QuestionCount} q)");
                if (string.Equals(s.Status, "Damaged", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s.LastError))
                    sb.AppendLine($"      Error: {s.LastError}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
