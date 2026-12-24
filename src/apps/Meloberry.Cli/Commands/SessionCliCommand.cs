using System.Globalization;
using System.Text;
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
        "session <list [--limit 10] [--all] | create [--title text] [--desc text] [--preset id] | info [sessionId] [--session id] | rename [sessionId] --title text [--desc text] [--session id] | rm <sessionId> | upload <file> [--session id] [--role source|asset] | checkout [sessionId] --dir <folder> [--session id] [--no-uploads] [--no-draft] | pull [sessionId] --out <dir> [--session id] [--uploads] | library [--kind image|pdf|markdown|text] [--session id] | assets [sessionId] [--session id] [--unused] [--prune] | optimize <sha256|file> [--max-dim 1920] [--quality 85] [--to-jpeg] | cleanup>";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "no-uploads", "no-draft", "uploads", "unused", "prune", "to-jpeg"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "limit", "title", "desc", "preset", "session", "role", "dir", "out", "kind", "max-dim", "quality"
    };

    public SessionCliCommand()
        : base(new CommandDescriptor(
            Verb: "session",
            Usage: UsageText,
            Description: "Manages LocalAppData study sessions, deduplicated uploads vault assets, disposable agent workbenches, and session metadata pulls.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Sessions are stored safely in <app-data>/sessions/<sessionId> and uploaded materials are SHA-256 deduplicated in <app-data>/uploads/. Use '--session <id>' or checkout a disposable workbench folder (.meloberry-session) to target a session without coupling to the Studio GUI.",
            OptionsHelp:
            [
                "--limit <n>        Maximum recent sessions to show on 'session list' (default 10, range 1..500).",
                "--all              List all cataloged sessions instead of only the most recent ones.",
                "--session <id>     Explicit managed session ID (overrides .meloberry-session pointer).",
                "--title <text>     Session title for 'session create' or 'session rename'.",
                "--desc <text>      Session description for 'session create' or 'session rename'.",
                "--preset <id>      Starter preset ID for 'session create'.",
                "--role <name>      Upload role on 'session upload' (default 'source'; e.g. 'source' or 'asset').",
                "--dir <folder>     Destination disposable workbench directory for 'session checkout'.",
                "--no-uploads       Skip copying read-only Vault uploads during 'session checkout'.",
                "--no-draft         Skip writing session-draft.snapshot.json during 'session checkout'.",
                "-o, --out <dir>    Destination output directory for 'session pull'.",
                "--uploads          Also materialize linked Vault uploads into <out>/uploads/ on 'session pull'.",
                "--kind <type>      Filter 'session library' by media kind ('image', 'pdf', 'markdown', 'text').",
                "--unused           Show only unused session assets on 'session assets'.",
                "--prune            Delete unused session assets (and orphaned Vault files) on 'session assets'.",
                "--max-dim <px>     Max pixel dimension for 'session optimize' (default 1920, range 256..8192).",
                "--quality <40..100> JPEG quality for 'session optimize' (default 85).",
                "--to-jpeg          Convert opaque PNG/BMP to JPEG during 'session optimize'."
            ],
            Examples:
            [
                "mby session list --json",
                "mby session create --title \"Cardiac Cycle\" --json",
                "mby session upload ./lecture.pdf --session Session_2026... --json",
                "mby session checkout Session_2026... --dir ./agent-work --json",
                "mby session pull Session_2026... --out ./exported_meta --uploads --json",
                "mby session library --json",
                "mby session assets Session_2026... --unused --prune --json",
                "mby session optimize ./huge_photo.png --max-dim 1600 --to-jpeg --json",
                "mby session rm Session_2026... --json",
                "mby session cleanup --json"
            ]))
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
        UploadSessionAssetHandler uploadHandler,
        CleanupUploadVaultHandler cleanupHandler,
        GetMediaLibraryHandler mediaLibraryHandler,
        ScanUnusedSessionAssetsHandler scanUnusedAssetsHandler,
        PruneUnusedSessionAssetsHandler pruneUnusedAssetsHandler,
        OptimizeMediaImageHandler optimizeImageHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "list":
                    return await HandleListAsync(context);
                case "create":
                    return await HandleCreateAsync(context);
                case "info":
                    return await HandleInfoAsync(context);
                case "rename":
                    return await HandleRenameAsync(context);
                case "rm":
                case "delete":
                    return await HandleRemoveAsync(context);
                case "upload":
                    return await HandleUploadAsync(context);
                case "checkout":
                    return await HandleCheckoutAsync(context);
                case "pull":
                    return await HandlePullAsync(context);
                case "library":
                    return await HandleLibraryAsync(context);
                case "assets":
                    return await HandleAssetsAsync(context);
                case "optimize":
                    return await HandleOptimizeAsync(context);
                case "cleanup":
                    return await HandleCleanupAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown session subcommand '{sub}'. Use 'list', 'create', 'info', 'rename', 'rm', 'upload', 'checkout', 'pull', 'library', 'assets', 'optimize', or 'cleanup'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleListAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session list [--limit 10] [--all]", context.GlobalOptions.Json);

            int limit = 10;
            var rawLimit = context.GetOptionValue("limit");
            if (!string.IsNullOrWhiteSpace(rawLimit))
            {
                if (!int.TryParse(rawLimit, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 1 || limit > 500)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Invalid --limit '{rawLimit}'. Provide an integer between 1 and 500.",
                        context.GlobalOptions.Json);
                }
            }

            IReadOnlyList<WorkspaceListItem> sessions = context.HasFlag("all")
                ? await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, context.CancellationToken)
                : await workspaceRepository.ListRecentSessionsAsync(limit, context.CancellationToken);

            var payload = new
            {
                count = sessions.Count,
                sessions
            };

            CliCommandHelpers.WriteOutput(context, payload, FormatSessionList(sessions));
            return ExitCodes.Success;
        }

        private Task<int> HandleCreateAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session create [--title text] [--desc text] [--preset id]",
                    context.GlobalOptions.Json));

            return CliCommandHelpers.FinishAsync(
                context,
                createHandler.HandleAsync(
                    new CreateManagedSessionCommand(
                        Title: context.GetOptionValue("title"),
                        Description: context.GetOptionValue("desc"),
                        PresetId: context.GetOptionValue("preset")),
                    context.CancellationToken),
                r => $"Created session {r.SessionId} ({r.Draft.Title ?? "Untitled"}) at {r.StorageDirectory}");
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
            if (string.Equals(entry.Status, "Published", StringComparison.OrdinalIgnoreCase))
            {
                var diagRes = await workspaceRepository.FindSessionWithDiagnosticsAsync(sessionId, context.CancellationToken);
                if (!diagRes.IsSuccess)
                {
                    diagnosticError = diagRes.Error!.Description;
                    entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken) ?? entry;
                }
            }

            var uploads = await uploadVaultStore.ListSessionUploadsAsync(sessionId, context.CancellationToken);
            var payload = new
            {
                session = entry,
                diagnosticError,
                uploads
            };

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
            var renameRes = await workspaceRepository.RenameSessionAsync(resolvedRes.Value.SessionId, title, hasDesc ? desc : null, context.CancellationToken);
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
                        useMelomgForPdfs: null,
                        allowPlaceholdersOnFinalize: null,
                        sourceText: null,
                        hasSourceText: false);
                    if (patchRes.IsSuccess)
                        await draftRepository.SaveAsync(renameRes.Value.StorageDirectory, draftRes.Value, context.CancellationToken);
                }
            }

            CliCommandHelpers.WriteOutput(context, renameRes.Value, $"Renamed {renameRes.Value.Id} -> \"{renameRes.Value.Title}\"");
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

        private Task<int> HandleUploadAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session upload <file> [--session id] [--role source|asset]",
                    context.GlobalOptions.Json));

            var sourcePath = context.PositionalArgs[1];
            var explicitId = context.GetOptionValue("session");
            var role = context.GetOptionValue("role") ?? "source";

            return CliCommandHelpers.FinishAsync(
                context,
                uploadHandler.HandleAsync(
                    new UploadSessionAssetCommand(explicitId, sourcePath, role),
                    context.CancellationToken),
                r => r.Deduplicated
                    ? $"Linked existing Vault asset {r.AssetAlias} (SHA-256 deduplicated, {r.ByteLength} bytes)."
                    : $"Uploaded {r.AssetAlias} to Vault ({r.ByteLength} bytes, sha256={r.Sha256[..12]}...).");
        }

        private Task<int> HandleCheckoutAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: session checkout [sessionId] --dir <folder> [--session id] [--no-uploads] [--no-draft]",
                    context.GlobalOptions.Json));

            var targetDir = context.GetOptionValue("dir") ?? context.GetOptionValue("out");
            if (string.IsNullOrWhiteSpace(targetDir))
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Option '--dir <folder>' is required for 'session checkout'.",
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

            var outDir = context.GetOptionValue("out") ?? context.GetOptionValue("dir");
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

        private async Task<int> HandleLibraryAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session library [--kind image|pdf|markdown|text] [--session id]", context.GlobalOptions.Json);

            var kind = context.GetOptionValue("kind");
            var sessionId = context.GetOptionValue("session");
            var overview = await mediaLibraryHandler.HandleAsync(new GetMediaLibraryQuery(kind, sessionId), context.CancellationToken);

            var sb = new StringBuilder();
            sb.AppendLine($"Media Library: {overview.UniqueAssetCount} unique asset(s), {overview.TotalReferenceCount} session link(s), {overview.OrphanedAssetCount} orphan(s).");
            sb.AppendLine($"  Stored: {overview.UniqueBytes} B | Logical: {overview.LogicalReferencedBytes} B | Dedup saved: {overview.SavedBytes} B");
            foreach (var a in overview.Assets)
            {
                var cacheTag = !string.IsNullOrWhiteSpace(a.MelomgCacheKey) ? $" [melomg:{a.MelomgCacheKey}]" : string.Empty;
                sb.AppendLine($"  - {a.Sha256[..12]}  [{a.MediaKind}] {a.Extension}  {a.ByteLength} B  refs={a.ReferenceCount}{cacheTag}");
            }

            CliCommandHelpers.WriteOutput(context, overview, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleAssetsAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session assets [sessionId] [--session id] [--unused] [--prune]", context.GlobalOptions.Json);

            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null);

            if (context.HasFlag("prune"))
            {
                var pruneRes = await pruneUnusedAssetsHandler.HandleAsync(
                    new PruneUnusedSessionAssetsCommand(
                        SessionId: explicitId,
                        PruneVaultOrphans: true,
                        Source: "cli"),
                    context.CancellationToken);
                if (!pruneRes.IsSuccess)
                    return pruneRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var p = pruneRes.Value;
                CliCommandHelpers.WriteOutput(
                    context,
                    p,
                    $"Pruned {p.RemovedFileCount} unused asset file(s) ({p.ReclaimedBytes} bytes) and {p.VaultOrphansRemoved} Vault orphan(s).");
                return ExitCodes.Success;
            }

            var scanRes = await scanUnusedAssetsHandler.HandleAsync(
                new ScanUnusedSessionAssetsCommand(SessionId: explicitId),
                context.CancellationToken);
            if (!scanRes.IsSuccess)
                return scanRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = scanRes.Value;
            var sb = new StringBuilder();
            sb.AppendLine($"Session Assets ({r.SessionId ?? r.StorageDirectory}): {r.TotalAssetFileCount} total, {r.ReferencedAssetCount} referenced, {r.UnusedAssetCount} unused ({r.UnusedAssetBytes} bytes).");
            foreach (var u in r.UnusedAssets)
                sb.AppendLine($"  - [unused] {u.RelativePath} ({u.ByteLength} B)");

            CliCommandHelpers.WriteOutput(context, r, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleOptimizeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session optimize <sha256|filePath> [--max-dim 1920] [--quality 85] [--to-jpeg]", context.GlobalOptions.Json);

            int maxDim = 1920;
            var rawMax = context.GetOptionValue("max-dim");
            if (!string.IsNullOrWhiteSpace(rawMax) &&
                (!int.TryParse(rawMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxDim) || maxDim < 256 || maxDim > 8192))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --max-dim '{rawMax}'. Provide an integer between 256 and 8192.", context.GlobalOptions.Json);

            int quality = 85;
            var rawQ = context.GetOptionValue("quality");
            if (!string.IsNullOrWhiteSpace(rawQ) &&
                (!int.TryParse(rawQ, NumberStyles.Integer, CultureInfo.InvariantCulture, out quality) || quality < 40 || quality > 100))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --quality '{rawQ}'. Provide an integer between 40 and 100.", context.GlobalOptions.Json);

            var target = context.PositionalArgs[1].Trim();
            bool isSha = target.Length == 64 && target.All(Uri.IsHexDigit) && !File.Exists(target);

            var cmd = new OptimizeMediaImageCommand(
                Sha256: isSha ? target : null,
                FilePath: isSha ? null : target,
                MaxDimensionPx: maxDim,
                JpegQuality: quality,
                ConvertLargePngPhotosToJpeg: context.HasFlag("to-jpeg"));

            return await CliCommandHelpers.FinishAsync(
                context,
                optimizeImageHandler.HandleAsync(cmd, context.CancellationToken),
                r => r.WasModified
                    ? $"Optimized '{r.OutputFilePath}': {r.OriginalWidth}x{r.OriginalHeight} -> {r.OptimizedWidth}x{r.OptimizedHeight}, saved {r.SavedBytes} bytes."
                    : "Image was already optimal.");
        }

        private async Task<int> HandleCleanupAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: session cleanup", context.GlobalOptions.Json);

            var res = await cleanupHandler.HandleAsync(context.CancellationToken);
            CliCommandHelpers.WriteOutput(
                context,
                res,
                $"Vault cleanup complete: removed {res.RemovedAssetCount} orphaned asset(s), reclaimed {res.ReclaimedBytes} byte(s).");
            return ExitCodes.Success;
        }

        private static string FormatSessionList(IReadOnlyList<WorkspaceListItem> sessions)
        {
            if (sessions.Count == 0)
                return "No managed sessions found. Create one with 'mby session create --title \"My Study Session\"'.";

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
                sb.AppendLine($"  {s.Id}  {title}{guiTag}{statusTag}  ({s.ArticleCount} art, {s.QuestionCount} q)");
                if (string.Equals(s.Status, "Damaged", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s.LastError))
                    sb.AppendLine($"      Error: {s.LastError}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
