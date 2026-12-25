using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class PkgCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "include-layout", "copy", "overwrite", "activate-bridge"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "out", "title", "description", "platform", "workspace"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["export"] = new(
                "pkg export <wsId> <desktop|android> [outPath] [--include-layout]",
                "Runs mandatory lint and exports a single session into a SHA-256 verified .mbypkg v0 archive.",
                OptionsHelp: ["--include-layout  Bundle non-default layout profiles & entity overrides."],
                Examples: ["mby pkg export Session_2026... android ./chapter2.mbypkg --json"]),
            ["export-course"] = new(
                "pkg export-course <wsId...> [--title t] [--description d] [--platform desktop|android] [-o outPath] [--include-layout]",
                "Exports multiple study sessions into a single Course Pack .mbypkg v0 archive.",
                OptionsHelp:
                [
                    "--title <text>        Course pack display title.",
                    "--description <text>  Course pack description.",
                    "--platform <p>        'desktop' (default) or 'android'.",
                    "-o, --out <path>      Output .mbypkg path or directory.",
                    "--include-layout      Bundle non-default layout profiles."
                ],
                Examples: ["mby pkg export-course Session_A Session_B --title \"Cardiology\" -o ./cardiology.mbypkg --json"]),
            ["inspect"] = new(
                "pkg inspect <file.mbypkg>",
                "Validates integrity and prints package metadata without touching the database.",
                Examples: ["mby pkg inspect ./chapter2.mbypkg --json"]),
            ["import"] = new(
                "pkg import <file.mbypkg> [destDir] [--copy|--overwrite]",
                "Imports a .mbypkg archive into workspace storage with explicit conflict handling.",
                OptionsHelp:
                [
                    "--copy       Allocate fresh session ID(s) on conflict and rewrite cross-session links.",
                    "--overwrite  Atomically replace existing session(s) in place with rollback safety."
                ],
                Examples: ["mby pkg import ./chapter2.mbypkg ./.meloberry/workspaces --copy --json"]),
            ["open-for-edit"] = new(
                "pkg open-for-edit <file.mbypkg> [--workspace dir] [--activate-bridge]",
                "Unpacks a .mbypkg archive into an editable draft workspace (.meloberry/draft.json + assets/).",
                OptionsHelp:
                [
                    "--workspace <dir>  Target editable workspace directory (allocates a managed session if omitted).",
                    "--activate-bridge  Also generate AGENTS.md, mby_builder.py, and ./docs/ inside the unpacked workspace."
                ],
                Examples: ["mby pkg open-for-edit ./chapter2.mbypkg --workspace ./edit_ws --activate-bridge --json"])
        };

    public PkgCliCommand()
        : base(new CommandDescriptor(
            Verb: "pkg",
            Usage: "pkg <export|export-course|inspect|import|open-for-edit> [args...]",
            Description: "Exports single-session or multi-session Course Pack .mbypkg v0 archives, inspects or imports packages, or unpacks a package into an editable draft workspace.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Runs mandatory lint before export. Import fails safely on conflict unless --copy or --overwrite is passed.",
            OptionsHelp:
            [
                "--include-layout     Bundle non-default global layout profiles & entity layoutOverrides inside the .mbypkg.",
                "--copy               On import conflict, allocate fresh session ID(s) and rewrite internal cross-session links.",
                "--overwrite          On import conflict, atomically replace existing session(s) in place with rollback safety.",
                "-o, --out <path>     Output .mbypkg file path or directory (for export-course).",
                "--title <text>       Course pack display title (for export-course).",
                "--description <text> Course pack description (for export-course).",
                "--platform <p>       Target platform for export-course: 'desktop' (default) or 'android'.",
                "--workspace <dir>    Target editable workspace directory for 'pkg open-for-edit'.",
                "--activate-bridge    Export AGENTS.md, mby_builder.py, and ./docs/ during 'pkg open-for-edit'."
            ],
            Examples:
            [
                "mby pkg export Session_2026... android ./chapter2.mbypkg --json",
                "mby pkg export-course Session_A Session_B --title \"Cardiology\" -o ./cardiology.mbypkg --json",
                "mby pkg inspect ./chapter2.mbypkg --json",
                "mby pkg import ./chapter2.mbypkg ./.meloberry/workspaces --copy --json",
                "mby pkg open-for-edit ./chapter2.mbypkg --workspace ./edit_ws --activate-bridge --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ExportPackageHandler exportHandler,
        ExportCoursePackHandler exportCourseHandler,
        InspectPackageHandler inspectHandler,
        ImportPackageHandler importHandler,
        OpenPackageForEditingHandler openForEditHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg <export|export-course|inspect|import|open-for-edit> ...", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (sub == "export")
            {
                if (context.PositionalArgs.Count is < 3 or > 4)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg export <wsId> <desktop|android> [outPath] [--include-layout]", context.GlobalOptions.Json);

                var wsId = context.PositionalArgs[1];
                var platform = context.PositionalArgs[2];
                var outPath = context.PositionalArgs.Count == 4 ? context.PositionalArgs[3] : context.GetOptionValue("out");
                bool includeLayout = context.HasFlag("include-layout");

                var res = await exportHandler.HandleAsync(new ExportPackageCommand(wsId, outPath, platform, includeLayout), context.CancellationToken);
                if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = res.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new { v.TargetId, v.PackagePath, v.TargetPlatform, v.IncludedLayout }
                    : v;
                CliCommandHelpers.WriteOutput(context, payload, $"Exported {v.TargetPlatform} package to '{v.PackagePath}'");
                return ExitCodes.Success;
            }

            if (sub == "export-course")
            {
                if (context.PositionalArgs.Count < 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg export-course <wsId1> [wsId2...] [--title \"Course\"] [--description \"...\"] [--platform desktop|android] [-o outPath] [--include-layout]", context.GlobalOptions.Json);

                var sessionIds = context.PositionalArgs.Skip(1).ToList();
                var title = context.GetOptionValue("title");
                var description = context.GetOptionValue("description");
                var platform = context.GetOptionValue("platform") ?? "desktop";
                var outPath = context.GetOptionValue("out");
                bool includeLayout = context.HasFlag("include-layout");

                var res = await exportCourseHandler.HandleAsync(new ExportCoursePackCommand(sessionIds, title, description, outPath, platform, includeLayout), context.CancellationToken);
                if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = res.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new { v.CourseId, v.Title, sessionCount = v.SessionIds.Count, v.PackagePath, v.TargetPlatform }
                    : v;
                CliCommandHelpers.WriteOutput(context, payload, $"Exported course pack '{v.Title}' ({v.SessionIds.Count} session(s)) to '{v.PackagePath}'");
                return ExitCodes.Success;
            }

            if (sub == "inspect")
            {
                if (context.PositionalArgs.Count != 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg inspect <mbypkgPath>", context.GlobalOptions.Json);

                var pkgPath = context.PositionalArgs[1];
                var res = await inspectHandler.HandleAsync(new InspectPackageQuery(pkgPath, IncludeCoverThumbnail: false, CheckConflicts: true), context.CancellationToken);
                if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = res.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.Kind,
                        v.Preview.Title,
                        v.Preview.SessionCount,
                        v.Preview.ArticleCount,
                        v.Preview.QuestionCount,
                        v.Preview.AssetCount,
                        v.IntegrityStatus,
                        v.IntegrityVerified
                    }
                    : v;
                CliCommandHelpers.WriteOutput(
                    context,
                    payload,
                    $"{v.Preview.Title} [{v.Kind}] | sessions={v.Preview.SessionCount}, articles={v.Preview.ArticleCount}, questions={v.Preview.QuestionCount}, assets={v.Preview.AssetCount} | integrity={v.IntegrityStatus}");
                return ExitCodes.Success;
            }

            if (sub == "import")
            {
                if (context.PositionalArgs.Count is < 2 or > 3)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg import <mbypkgPath> [destDir] [--copy | --overwrite]", context.GlobalOptions.Json);

                bool useCopy = context.HasFlag("copy");
                bool useOverwrite = context.HasFlag("overwrite");
                if (useCopy && useOverwrite)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Options '--copy' and '--overwrite' are mutually exclusive.", context.GlobalOptions.Json);

                var policy = useCopy
                    ? PackageConflictPolicy.Copy
                    : useOverwrite
                        ? PackageConflictPolicy.Overwrite
                        : PackageConflictPolicy.Fail;

                var pkgPath = context.PositionalArgs[1];
                var destDir = context.PositionalArgs.Count == 3 ? context.PositionalArgs[2] : null;
                var res = await importHandler.HandleAsync(new ImportPackageCommand(pkgPath, destDir, policy), context.CancellationToken);
                if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = res.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new { v.ImportedId, v.Kind, v.StorageDirectory, sessionCount = v.Sessions?.Count ?? 1 }
                    : v;
                var text = v.Kind == "course" && v.Sessions is { Count: > 1 }
                    ? $"Imported course pack {v.PackageId} ({v.Sessions.Count} sessions) into '{Path.GetDirectoryName(v.StorageDirectory)}'"
                    : $"Imported {v.Kind} {v.ImportedId} into '{v.StorageDirectory}'";
                CliCommandHelpers.WriteOutput(context, payload, text);
                return ExitCodes.Success;
            }

            if (sub == "open-for-edit")
            {
                if (context.PositionalArgs.Count != 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg open-for-edit <mbypkgPath> [--workspace dir] [--activate-bridge]", context.GlobalOptions.Json);

                var pkgPath = context.PositionalArgs[1];
                var res = await openForEditHandler.HandleAsync(
                    new OpenPackageForEditingCommand(
                        PackagePath: pkgPath,
                        WorkingDirectory: context.GetOptionValue("workspace"),
                        ActivateAgentBridge: context.HasFlag("activate-bridge")),
                    context.CancellationToken);
                if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = res.Value;
                object payload = context.GlobalOptions.Verbose
                    ? v
                    : new
                    {
                        v.WorkspacePath,
                        v.ImportedWorkspaceId,
                        v.ImportedKind,
                        title = v.Draft.Title,
                        componentCount = v.Draft.Components?.Count ?? 0,
                        specCount = v.Draft.Components?.Sum(c => c.OrderedItems?.Count ?? 0) ?? 0,
                        v.CopiedAssetCount,
                        v.AgentsMdPath
                    };
                CliCommandHelpers.WriteOutput(
                    context,
                    payload,
                    $"Opened '{v.ImportedWorkspaceId}' for editing at '{v.WorkspacePath}' ({v.CopiedAssetCount} asset(s) extracted).");
                return ExitCodes.Success;
            }

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown pkg subcommand '{sub}'. Use 'export', 'export-course', 'inspect', 'import', or 'open-for-edit'.", context.GlobalOptions.Json);
        }
    }
}
