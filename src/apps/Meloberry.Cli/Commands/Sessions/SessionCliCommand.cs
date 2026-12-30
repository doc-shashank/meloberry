using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class SessionCliCommand : CliCommand
{
    private const string UsageText =
        "session <list|create|info|update|save|export-ir|checkout|taxonomy> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearableDesc = new(StringComparer.OrdinalIgnoreCase) { "desc" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "session list [--limit 10] [--all]",
                Summary: "List recent or all saved study sessions.",
                Description: "Lists saved study sessions from the library, ordered by recent activity.\nReturns each session's ID, title, subject, topic, and counts.",
                Options:
                [
                    new("--limit <n>", "Maximum recent sessions to return (default 10, range 1..500)."),
                    new("--all", "Return all saved sessions instead of only recent ones.")
                ],
                Examples:
                [
                    "mby session list --json",
                    "mby session list --limit 25 --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "limit" },
                MutuallyExclusiveOptions: [new OptionExclusion("limit", "all", "Cannot specify both '--limit' and '--all' together.")]),
            ["create"] = new(
                Usage: "session create --subject <name> --topic <name> [--title text] [--desc text] [--preset id]",
                Summary: "Create a new study session with Subject and Topic taxonomy.",
                Description: "Creates a new study session under the given Subject and Topic, optionally initialized from a workflow preset.\nReturns the new session ID and metadata.",
                Options:
                [
                    new("--subject <name>", "Required Subject name (run 'mby session taxonomy --json' to reuse existing names)."),
                    new("--topic <name>", "Required Subject-scoped Topic name."),
                    new("--title <text>", "Display title for the session."),
                    new("--desc <text>", "Short description of the session."),
                    new("--preset <id>", "Starter workflow preset ID (discover via 'mby preset list --json').")
                ],
                Examples:
                [
                    "mby session create --subject \"Cardiology\" --topic \"Cardiac Cycle\" --title \"Systole & Diastole\" --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "topic", "title", "desc", "preset" }),
            ["info"] = new(
                Usage: "session info [sessionId]",
                Summary: "Inspect a session's metadata, readiness, and attached files.",
                Description: "Displays metadata, item counts, readiness diagnostics, and attached source files for a session.\nOmit sessionId inside a checked-out workbench to inspect the linked session.",
                Examples:
                [
                    "mby session info Session_2026... --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["update"] = new(
                Usage: "session update [sessionId] [--title text] [--desc text] [--subject name] [--topic name]",
                Summary: "Update a session's title, description, Subject, or Topic.",
                Description: "Updates metadata or taxonomy on an existing session (at least one option is required).\nReturns the updated session metadata.",
                Options:
                [
                    new("--title <text>", "New session display title."),
                    new("--desc <text>", "New session description (pass an empty string to clear)."),
                    new("--subject <name>", "Updated Subject name."),
                    new("--topic <name>", "Updated Topic name.")
                ],
                Examples:
                [
                    "mby session update Session_2026... --title \"Renal Physiology\" --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "title", "desc", "subject", "topic" }),
            ["save"] = new(
                Usage: "session save <session.json|-> [--session id] [--attach-source <file>...]",
                Summary: "Validate and save session.json into the session library.",
                Description: "Validates a session.json file (or stdin '-') and saves it to the library, updating the target session in place when --session or a linked workbench is present.\nReturns the saved session ID and summary counts.",
                Options:
                [
                    new("--session <id>", "Target session ID to overwrite in place (defaults to the linked workbench session if present)."),
                    new("--attach-source <file>", "Attach a source file (such as a PDF) to the session (repeatable).")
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
                Summary: "Export a saved session to session.json.",
                Description: "Exports a saved study session as editable session.json to the -o file path or stdout.\nReturns the written path (or JSON content when -o is omitted).",
                Options:
                [
                    new("-o, --out <file>", "Destination file path for the exported session.json."),
                    new("--force", "Overwrite the destination file if it already exists.")
                ],
                Examples:
                [
                    "mby session export-ir Session_2026... -o ./session.json --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out" }),
            ["checkout"] = new(
                Usage: "session checkout [sessionId] -o, --out <folder> [--no-uploads] [--no-session-json] [--force]",
                Summary: "Create a linked authoring workbench folder for a session.",
                Description: "Creates an authoring folder linked to a saved session containing AGENTS.md, mby_builder.py, ./docs/, session.json, and attached source files.\nReturns the workbench path and list of exported files.",
                Options:
                [
                    new("-o, --out <folder>", "Destination workbench directory (required)."),
                    new("--no-uploads", "Skip copying attached source files into the workbench."),
                    new("--no-session-json", "Skip exporting ./session.json into the workbench."),
                    new("--force", "Overwrite existing session.json or AGENTS.md files in the destination.")
                ],
                Examples:
                [
                    "mby session checkout Session_2026... -o ./agent-work --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-uploads", "no-session-json", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out" }),
            ["taxonomy"] = new(
                Usage: "session taxonomy [--subject name] [--status active|orphaned]",
                Summary: "List canonical Subjects and Topics with session counts.",
                Description: "Lists all registered Subjects and Subject-scoped Topics along with their active session counts.\nUse this before 'session create' to reuse existing taxonomy names.",
                Options:
                [
                    new("--subject <name>", "Filter results to a single Subject name."),
                    new("--status <active|orphaned>", "Filter entries by 'active' or 'orphaned' status.")
                ],
                Examples:
                [
                    "mby session taxonomy --json",
                    "mby session taxonomy --subject \"Cardiology\" --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "status" },
                MaxArgs: 0)
        };

    public SessionCliCommand()
        : base(new CommandDescriptor(
            Verb: "session",
            Usage: UsageText,
            Summary: "Create, inspect, update, save, export, and check out study sessions.",
            Description: "Manages study sessions in the library, saves or exports session.json, checks out authoring workbenches, and lists Subject/Topic taxonomy.\nInside a checked-out workbench folder, [sessionId] may be omitted to target the linked session.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        IWorkspaceRepository workspaceRepository,
        ManagedSessionResolver sessionResolver,
        IUploadVaultStore uploadVaultStore,
        CreateManagedSessionHandler createHandler,
        CheckoutAgentWorkbenchHandler checkoutHandler,
        ApplySpecHandler applySpecHandler,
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
                "update" => await HandleUpdateAsync(context),
                "save" => await HandleSaveAsync(context),
                "export-ir" => await HandleExportIrAsync(context),
                "checkout" => await HandleCheckoutAsync(context),
                "taxonomy" => await HandleTaxonomyAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown session subcommand '{sub}'. Use 'list', 'create', 'info', 'update', 'save', 'export-ir', 'checkout', or 'taxonomy'.",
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
                    "Usage: session checkout [sessionId] -o, --out <folder> [--no-uploads] [--no-session-json] [--force]",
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
