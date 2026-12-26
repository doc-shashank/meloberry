using System.Text;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class MediaCliCommand : CliCommand
{
    private const string UsageText =
        "media <upload|library|assets|optimize|cleanup> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "unused", "to-jpeg"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "session", "workspace", "role", "kind", "limit", "max-dim", "quality"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["upload"] = new(
                Usage: "media upload <file> [--session id] [--role source|asset]",
                Description: "Ingests a file into the SHA-256 deduplicated Vault and links it to a managed session.",
                OptionsHelp:
                [
                    "--session <id>    Target managed session ID (defaults to .meloberry-session pointer).",
                    "--role <name>     Upload role: 'source' (default) or 'asset'."
                ],
                Examples: ["mby media upload ./lecture.pdf --session Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session", "role" }),
            ["library"] = new(
                Usage: "media library [--kind image|pdf|markdown|text] [--session id] [--limit 25] [--all]",
                Description: "Inspects deduplicated Vault assets, storage savings, and reference counts.",
                OptionsHelp:
                [
                    "--kind <type>     Filter by media kind ('image', 'pdf', 'markdown', 'text').",
                    "--session <id>    Filter to assets linked to a specific session.",
                    "--limit <n>       Maximum assets returned (default 25, range 1..500).",
                    "--all             Return all matching Vault assets without truncation."
                ],
                Examples: ["mby media library --json", "mby media library --kind image --limit 10 --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "kind", "session", "limit" }),
            ["assets"] = new(
                Usage: "media assets <list|prune> [sessionId] [options]",
                Description: "Lists session/workspace assets ('assets list') or deletes unused files ('assets prune').",
                Examples:
                [
                    "mby media assets list Session_2026... --unused --json",
                    "mby media assets prune Session_2026... --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["assets list"] = new(
                Usage: "media assets list [sessionId] [--session id] [--workspace dir] [--unused] [--limit 50] [--all]",
                Description: "Scans session/workspace assets and optionally filters to unused files (--unused).",
                OptionsHelp:
                [
                    "--session <id>    Target managed session ID.",
                    "--workspace <dir> Target workspace directory.",
                    "--unused          List only unreferenced/unused asset files.",
                    "--limit <n>       Maximum asset rows returned (default 50, range 1..500).",
                    "--all             Return all rows without truncation."
                ],
                Examples:
                [
                    "mby media assets list Session_2026... --json",
                    "mby media assets list Session_2026... --unused --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "unused", "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session", "workspace", "limit" }),
            ["assets prune"] = new(
                Usage: "media assets prune [sessionId] [--session id] [--workspace dir]",
                Description: "Deletes unused session assets and orphaned Vault files.",
                OptionsHelp:
                [
                    "--session <id>    Target managed session ID.",
                    "--workspace <dir> Target workspace directory."
                ],
                Examples: ["mby media assets prune Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session", "workspace" }),
            ["optimize"] = new(
                Usage: "media optimize <sha256|shaPrefix|filePath> [--max-dim 1920] [--quality 85] [--to-jpeg]",
                Description: "Resizes/recompresses a Vault image (by SHA-256 or unique prefix) or standalone image file.",
                OptionsHelp:
                [
                    "--max-dim <px>      Max pixel dimension (default 1920, range 256..8192).",
                    "--quality <40..100> JPEG quality (default 85).",
                    "--to-jpeg           Convert opaque PNG/BMP to JPEG."
                ],
                Examples: ["mby media optimize ./huge_photo.png --max-dim 1600 --to-jpeg --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "to-jpeg" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "max-dim", "quality" }),
            ["cleanup"] = new(
                Usage: "media cleanup",
                Description: "Deletes orphaned Vault files that are no longer referenced by any session.",
                Examples: ["mby media cleanup --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet)
        };

    public MediaCliCommand()
        : base(new CommandDescriptor(
            Verb: "media",
            Usage: UsageText,
            Description: "Manages deduplicated Uploads Vault media, session asset hygiene, image optimization, and orphan cleanup.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Uploaded materials are SHA-256 deduplicated under <app-data>/uploads/ and reference-counted across managed sessions.",
            OptionsHelp:
            [
                "--session <id>      Explicit managed session ID (overrides .meloberry-session pointer).",
                "--workspace <dir>   Target workspace directory for 'media assets'.",
                "--role <name>       Upload role on 'media upload' (default 'source'; e.g. 'source' or 'asset').",
                "--kind <type>       Filter 'media library' by media kind ('image', 'pdf', 'markdown', 'text').",
                "--limit <n>         Maximum items returned on 'media library' (default 25) or 'media assets' (default 50).",
                "--all               Disable default truncation on 'media library' or 'media assets list'.",
                "--unused            List only unused asset files on 'media assets list'.",
                "--max-dim <px>      Max pixel dimension for 'media optimize' (default 1920, range 256..8192).",
                "--quality <40..100> JPEG quality for 'media optimize' (default 85).",
                "--to-jpeg           Convert opaque PNG/BMP to JPEG during 'media optimize'."
            ],
            Examples:
            [
                "mby media upload ./lecture.pdf --session Session_2026... --json",
                "mby media library --kind image --json",
                "mby media assets list --session Session_2026... --unused --json",
                "mby media assets prune --session Session_2026... --json",
                "mby media optimize ./huge_photo.png --max-dim 1600 --to-jpeg --json",
                "mby media cleanup --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        UploadSessionAssetHandler uploadHandler,
        GetMediaLibraryHandler mediaLibraryHandler,
        ScanUnusedSessionAssetsHandler scanUnusedAssetsHandler,
        PruneUnusedSessionAssetsHandler pruneUnusedAssetsHandler,
        OptimizeMediaImageHandler optimizeImageHandler,
        CleanupUploadVaultHandler cleanupHandler,
        IWorkspaceRepository workspaceRepository) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            return sub switch
            {
                "upload" => await HandleUploadAsync(context),
                "library" => await HandleLibraryAsync(context),
                "assets" => await HandleAssetsAsync(context),
                "optimize" => await HandleOptimizeAsync(context),
                "cleanup" => await HandleCleanupAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown media subcommand '{sub}'. Use 'upload', 'library', 'assets', 'optimize', or 'cleanup'.",
                    context.GlobalOptions.Json)
            };
        }

        private Task<int> HandleUploadAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: media upload <file> [--session id] [--role source|asset]",
                    context.GlobalOptions.Json));

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "session", out var explicitId, out var sessErr))
                return Task.FromResult(sessErr!.Value);

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "role", out var rawRole, out var roleErr))
                return Task.FromResult(roleErr!.Value);

            var role = (rawRole ?? "source").ToLowerInvariant();
            if (role is not ("source" or "asset"))
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Media.InvalidRole",
                    $"Invalid --role '{rawRole}'. Allowed values: 'source', 'asset'.",
                    context.GlobalOptions.Json));

            var sourcePath = context.PositionalArgs[1];

            return CliCommandHelpers.FinishAsync(
                context,
                uploadHandler.HandleAsync(
                    new UploadSessionAssetCommand(explicitId, sourcePath, role),
                    context.CancellationToken),
                r => r.Deduplicated
                    ? $"Linked existing Vault asset {r.AssetAlias} (SHA-256 deduplicated, {r.ByteLength} bytes)."
                    : $"Uploaded {r.AssetAlias} to Vault ({r.ByteLength} bytes, sha256={r.Sha256[..12]}...).");
        }

        private async Task<int> HandleLibraryAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: media library [--kind image|pdf|markdown|text] [--session id] [--limit 25] [--all]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 25, out int limit, out int? limitErr))
                return limitErr!.Value;

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "kind", out var kind, out var kindErr))
                return kindErr!.Value;

            if (kind is not null)
            {
                var normKind = kind.ToLowerInvariant();
                if (normKind is not ("image" or "pdf" or "markdown" or "text"))
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Invalid --kind '{kind}'. Allowed values: 'image', 'pdf', 'markdown', 'text'.",
                        context.GlobalOptions.Json);
                kind = normKind;
            }

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "session", out var sessionId, out var sessionErr))
                return sessionErr!.Value;

            if (sessionId is not null)
            {
                var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, context.CancellationToken);
                if (entry is null)
                    return Result.Failure(SessionErrors.NotFound(sessionId)).ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            var overview = await mediaLibraryHandler.HandleAsync(new GetMediaLibraryQuery(kind, sessionId), context.CancellationToken);

            bool showAll = context.HasFlag("all");
            var sliced = showAll ? overview.Assets : overview.Assets.Take(limit).ToList();
            bool truncated = sliced.Count < overview.Assets.Count;

            var sb = new StringBuilder();
            sb.AppendLine($"Media Library: {overview.UniqueAssetCount} unique asset(s), {overview.TotalReferenceCount} session link(s), {overview.OrphanedAssetCount} orphan(s).");
            sb.AppendLine($"  Stored: {overview.UniqueBytes} B | Logical: {overview.LogicalReferencedBytes} B | Dedup saved: {overview.SavedBytes} B");
            foreach (var a in sliced)
            {
                var cacheTag = !string.IsNullOrWhiteSpace(a.PdfCacheKey) ? $" [pdf:{a.PdfCacheKey}]" : string.Empty;
                sb.AppendLine($"  - {a.Sha256[..Math.Min(12, a.Sha256.Length)]}  [{a.MediaKind}] {a.Extension}  {a.ByteLength} B  refs={a.ReferenceCount}{cacheTag}");
            }
            if (truncated)
                sb.AppendLine($"  ... showing {sliced.Count} of {overview.Assets.Count}. Pass '--all' or '--limit <n>' to expand.");

            object payload;
            if (context.GlobalOptions.Quiet)
            {
                payload = new
                {
                    overview.UniqueAssetCount,
                    overview.TotalReferenceCount,
                    overview.UniqueBytes,
                    overview.LogicalReferencedBytes,
                    overview.SavedBytes,
                    overview.OrphanedAssetCount
                };
            }
            else if (context.GlobalOptions.Verbose)
            {
                payload = new
                {
                    overview.UniqueAssetCount,
                    overview.TotalReferenceCount,
                    overview.UniqueBytes,
                    overview.LogicalReferencedBytes,
                    overview.SavedBytes,
                    overview.OrphanedAssetCount,
                    returnedCount = sliced.Count,
                    truncated,
                    assets = sliced
                };
            }
            else
            {
                payload = new
                {
                    overview.UniqueAssetCount,
                    overview.TotalReferenceCount,
                    overview.UniqueBytes,
                    overview.LogicalReferencedBytes,
                    overview.SavedBytes,
                    overview.OrphanedAssetCount,
                    returnedCount = sliced.Count,
                    truncated,
                    assets = sliced.Select(a => new
                    {
                        sha256Prefix = a.Sha256[..Math.Min(12, a.Sha256.Length)],
                        a.Extension,
                        a.MediaKind,
                        a.ByteLength,
                        a.PdfCacheKey,
                        a.PixelWidth,
                        a.PixelHeight,
                        a.ReferenceCount,
                        a.FileExistsOnDisk
                    }).ToList()
                };
            }

            CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleAssetsAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2 || context.PositionalArgs.Count > 3)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby media assets <list|prune> [sessionId] [--session id] [--workspace dir]", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            var explicitId = context.GetOptionValue("session")
                ?? (context.PositionalArgs.Count == 3 ? context.PositionalArgs[2] : null);
            var workspaceDir = context.GetOptionValue("workspace");

            if (action == "prune")
            {
                var pruneRes = await pruneUnusedAssetsHandler.HandleAsync(
                    new PruneUnusedSessionAssetsCommand(
                        SessionId: explicitId,
                        WorkspaceDirectory: workspaceDir,
                        PruneVaultOrphans: true,
                        Source: "cli"),
                    context.CancellationToken);
                if (!pruneRes.IsSuccess)
                    return pruneRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var p = pruneRes.Value;
                object prunePayload = context.GlobalOptions.Quiet
                    ? new
                    {
                        p.SessionId,
                        p.RemovedFileCount,
                        p.ReclaimedBytes,
                        p.VaultOrphansRemoved,
                        p.VaultReclaimedBytes
                    }
                    : p;
                CliCommandHelpers.WriteOutput(
                    context,
                    prunePayload,
                    $"Pruned {p.RemovedFileCount} unused asset file(s) ({p.ReclaimedBytes} bytes) and {p.VaultOrphansRemoved} Vault orphan(s).");
                return ExitCodes.Success;
            }

            if (action != "list")
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown media assets action '{action}'. Use 'list' or 'prune'.", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 50, out int limit, out int? limitErr))
                return limitErr!.Value;

            var scanRes = await scanUnusedAssetsHandler.HandleAsync(
                new ScanUnusedSessionAssetsCommand(SessionId: explicitId, WorkspaceDirectory: workspaceDir),
                context.CancellationToken);
            if (!scanRes.IsSuccess)
                return scanRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = scanRes.Value;
            bool unusedOnly = context.HasFlag("unused");
            bool showAll = context.HasFlag("all");

            if (unusedOnly)
            {
                var slicedUnused = showAll ? r.UnusedAssets : r.UnusedAssets.Take(limit).ToList();
                bool truncated = slicedUnused.Count < r.UnusedAssets.Count;

                var sb = new StringBuilder();
                sb.AppendLine($"Unused Assets ({r.SessionId ?? r.StorageDirectory}): {r.UnusedAssetCount} unused of {r.TotalAssetFileCount} total ({r.UnusedAssetBytes} bytes).");
                foreach (var u in slicedUnused)
                    sb.AppendLine($"  - [unused] {u.RelativePath} ({u.ByteLength} B)");
                if (truncated)
                    sb.AppendLine($"  ... showing {slicedUnused.Count} of {r.UnusedAssets.Count}. Pass '--all' or '--limit <n>' to expand.");

                object payload;
                if (context.GlobalOptions.Quiet)
                {
                    payload = new
                    {
                        r.SessionId,
                        r.StorageDirectory,
                        mode = "unused",
                        r.TotalAssetFileCount,
                        r.ReferencedAssetCount,
                        r.UnusedAssetCount,
                        r.TotalAssetBytes,
                        r.UnusedAssetBytes
                    };
                }
                else if (context.GlobalOptions.Verbose)
                {
                    payload = r with { UnusedAssets = slicedUnused };
                }
                else
                {
                    payload = new
                    {
                        r.SessionId,
                        r.StorageDirectory,
                        mode = "unused",
                        r.TotalAssetFileCount,
                        r.ReferencedAssetCount,
                        r.UnusedAssetCount,
                        r.TotalAssetBytes,
                        r.UnusedAssetBytes,
                        returnedCount = slicedUnused.Count,
                        truncated,
                        unusedAssets = slicedUnused.Select(u => new
                        {
                            u.RelativePath,
                            u.ByteLength,
                            companionCount = u.CompanionPaths.Count
                        }).ToList()
                    };
                }

                CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
                return ExitCodes.Success;
            }

            var unusedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in r.UnusedAssets)
            {
                unusedSet.Add(u.RelativePath);
                foreach (var c in u.CompanionPaths)
                    unusedSet.Add(c);
            }

            var assetsRoot = Path.Combine(r.StorageDirectory, "assets");
            var allAssetRows = Directory.Exists(assetsRoot)
                ? Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories)
                    .Select(full =>
                    {
                        var rel = PathConfinement.NormalizeRelativeAssetPath(Path.GetRelativePath(r.StorageDirectory, full))
                            ?? Path.GetRelativePath(r.StorageDirectory, full).Replace('\\', '/');
                        var len = new FileInfo(full).Length;
                        return new { relativePath = rel, byteLength = len, unused = unusedSet.Contains(rel) };
                    })
                    .OrderBy(a => a.relativePath, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];

            var slicedAll = showAll ? allAssetRows : allAssetRows.Take(limit).ToList();
            bool truncatedAll = slicedAll.Count < allAssetRows.Count;

            var sbAll = new StringBuilder();
            sbAll.AppendLine($"Session Assets ({r.SessionId ?? r.StorageDirectory}): {r.TotalAssetFileCount} total, {r.ReferencedAssetCount} referenced, {r.UnusedAssetCount} unused ({r.TotalAssetBytes} bytes total, {r.UnusedAssetBytes} unused).");
            foreach (var a in slicedAll)
                sbAll.AppendLine($"  - [{(a.unused ? "unused" : "used")}] {a.relativePath} ({a.byteLength} B)");
            if (truncatedAll)
                sbAll.AppendLine($"  ... showing {slicedAll.Count} of {allAssetRows.Count}. Pass '--all' or '--limit <n>' to expand.");

            object allPayload = context.GlobalOptions.Quiet
                ? new
                {
                    r.SessionId,
                    r.StorageDirectory,
                    mode = "all",
                    r.TotalAssetFileCount,
                    r.ReferencedAssetCount,
                    r.UnusedAssetCount,
                    r.TotalAssetBytes,
                    r.UnusedAssetBytes
                }
                : new
                {
                    r.SessionId,
                    r.StorageDirectory,
                    mode = "all",
                    r.TotalAssetFileCount,
                    r.ReferencedAssetCount,
                    r.UnusedAssetCount,
                    r.TotalAssetBytes,
                    r.UnusedAssetBytes,
                    returnedCount = slicedAll.Count,
                    truncated = truncatedAll,
                    assets = slicedAll
                };

            CliCommandHelpers.WriteOutput(context, allPayload, sbAll.ToString().TrimEnd());
            return ExitCodes.Success;
        }

        private async Task<int> HandleOptimizeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: media optimize <sha256|shaPrefix|filePath> [--max-dim 1920] [--quality 85] [--to-jpeg]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "max-dim", 256, 8192, 1920, out int maxDim, out int? maxDimErr))
                return maxDimErr!.Value;

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "quality", 40, 100, 85, out int quality, out int? qualityErr))
                return qualityErr!.Value;

            var target = context.PositionalArgs[1].Trim();
            string? resolvedSha = null;
            if (!File.Exists(target) && target.Length >= 8 && target.Length <= 64 && target.All(Uri.IsHexDigit))
            {
                if (target.Length == 64)
                {
                    resolvedSha = target.ToLowerInvariant();
                }
                else
                {
                    var overview = await mediaLibraryHandler.HandleAsync(new GetMediaLibraryQuery(MediaKind: null, SessionId: null), context.CancellationToken);
                    var matches = overview.Assets
                        .Where(a => a.Sha256.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matches.Count == 1)
                        resolvedSha = matches[0].Sha256;
                    else if (matches.Count > 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Media.AmbiguousShaPrefix", $"SHA-256 prefix '{target}' matched {matches.Count} Vault assets. Pass a longer prefix or full hash.", context.GlobalOptions.Json);
                }
            }

            var cmd = new OptimizeMediaImageCommand(
                Sha256: resolvedSha,
                FilePath: resolvedSha is null ? target : null,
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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: media cleanup", context.GlobalOptions.Json);

            var res = await cleanupHandler.HandleAsync(context.CancellationToken);
            CliCommandHelpers.WriteOutput(
                context,
                res,
                $"Vault cleanup complete: removed {res.RemovedAssetCount} orphaned asset(s), reclaimed {res.ReclaimedBytes} byte(s).");
            return ExitCodes.Success;
        }
    }
}
