using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class PkgCliCommand : CliCommand
{
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearableDesc = new(StringComparer.OrdinalIgnoreCase) { "desc" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["export"] = new(
                "pkg export <sessionId...> [--platform desktop|android] [-o outPath] [--title t] [--desc d] [--include-layout] [--skip-invalid]",
                "Runs mandatory lint and exports one session (or 2+ sessions / titled pack as a Course Pack) into a portable .mbypkg archive.",
                OptionsHelp:
                [
                    "--platform <p>    Target platform: 'desktop' (default) or 'android'.",
                    "-o, --out <path>  Output .mbypkg path or directory.",
                    "--title <text>    Course pack display title (creates a course pack).",
                    "--desc <text>     Course pack description.",
                    "--include-layout  Bundle non-default layout profiles & entity overrides.",
                    "--skip-invalid    Opt-in partial export: omit incomplete/lint-failing items and report skippedItems[]."
                ],
                Examples:
                [
                    "mby pkg export Session_2026... --platform android -o ./chapter2.mbypkg --json",
                    "mby pkg export Session_2026... --skip-invalid -o ./partial.mbypkg --json",
                    "mby pkg export Session_A Session_B --platform desktop --title \"Cardiology\" -o ./cardiology.mbypkg --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-layout", "skip-invalid" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "platform", "out", "title", "desc" }),
            ["inspect"] = new(
                "pkg inspect <file.mbypkg>",
                "Validates integrity and prints package metadata read-only.",
                Examples: ["mby pkg inspect ./chapter2.mbypkg --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["import"] = new(
                "pkg import <file.mbypkg> [destDir] [--copy|--overwrite]",
                "Imports a .mbypkg archive into the managed session library (or destDir) with explicit conflict handling.",
                OptionsHelp:
                [
                    "--copy       Allocate fresh session ID(s) on conflict and rewrite cross-session links.",
                    "--overwrite  Replace existing session(s) in place."
                ],
                Examples: ["mby pkg import ./chapter2.mbypkg --copy --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "copy", "overwrite" },
                AllowedValueOptions: EmptySet),
            ["open-for-edit"] = new(
                "pkg open-for-edit <file.mbypkg> [-o, --out dir] [--activate-bridge] [--force]",
                "Unpacks a .mbypkg archive into a managed session (when -o omitted) or an editable folder with canonical session.json + assets/.",
                OptionsHelp:
                [
                    "-o, --out <dir>    Target editable folder (emits canonical session.json + assets/; allocates a managed session if omitted).",
                    "--activate-bridge  Also generate AGENTS.md, mby_builder.py, and ./docs/ inside the unpacked folder.",
                    "--force            Overwrite an existing session.json in the destination folder."
                ],
                Examples: ["mby pkg open-for-edit ./chapter2.mbypkg -o ./edit_ws --activate-bridge --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "activate-bridge", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out" })
        };

    public PkgCliCommand()
        : base(new CommandDescriptor(
            Verb: "pkg",
            Usage: "pkg <export|inspect|import|open-for-edit> [args...]",
            Description: "Exports single-session or multi-session Course Pack .mbypkg archives, inspects or imports packages, or unpacks a package for editing.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Prerequisites: "Runs mandatory lint before export (strict by default; pass --skip-invalid to omit incomplete items). Import targets the managed session library by default and fails safely on conflict unless --copy or --overwrite is passed.",
            Examples:
            [
                "mby pkg export Session_2026... --platform android -o ./chapter2.mbypkg --json",
                "mby pkg export Session_A Session_B --title \"Cardiology\" -o ./cardiology.mbypkg --json",
                "mby pkg inspect ./chapter2.mbypkg --json",
                "mby pkg import ./chapter2.mbypkg --copy --json",
                "mby pkg open-for-edit ./chapter2.mbypkg -o ./edit_ws --activate-bridge --json"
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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg <export|inspect|import|open-for-edit> ...", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (sub == "export")
            {
                if (context.PositionalArgs.Count < 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg export <sessionId...> [--platform desktop|android] [-o outPath] [--title text] [--desc text] [--include-layout] [--skip-invalid]", context.GlobalOptions.Json);

                var sessionIds = context.PositionalArgs.Skip(1).ToList();
                var seenExportIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawSid in sessionIds)
                {
                    var trimmedSid = rawSid.Trim();
                    if (string.IsNullOrWhiteSpace(trimmedSid))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Session ID cannot be empty.", context.GlobalOptions.Json);
                    if (!seenExportIds.Add(trimmedSid))
                        return CliResultExtensions.WriteValidationError(context.Console, "Package.DuplicateSessionId", $"Duplicate session ID '{trimmedSid}' cannot be exported multiple times in one package.", context.GlobalOptions.Json);
                }

                var platform = context.GetOptionValue("platform") ?? "desktop";
                var outPath = context.GetOptionValue("out");
                var title = context.GetOptionValue("title");
                var description = context.GetOptionValue("desc");
                bool includeLayout = context.HasFlag("include-layout");
                bool skipInvalid = context.HasFlag("skip-invalid");

                bool isCoursePack = sessionIds.Count > 1 ||
                                    !string.IsNullOrWhiteSpace(title) ||
                                    !string.IsNullOrWhiteSpace(description);

                if (isCoursePack)
                {
                    var res = await exportCourseHandler.HandleAsync(
                        new ExportCoursePackCommand(sessionIds, title, description, outPath, platform, includeLayout, SkipInvalid: skipInvalid),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var v = res.Value;
                    object payload = context.GlobalOptions.Quiet
                        ? new { v.CourseId, v.Title, sessionCount = v.SessionIds.Count, v.PackagePath, v.TargetPlatform, skippedCount = v.SkippedItems?.Count ?? 0 }
                        : v;
                    CliCommandHelpers.WriteOutput(context, payload, $"Exported course pack '{v.Title}' ({v.SessionIds.Count} session(s)) to '{v.PackagePath}'");
                    return ExitCodes.Success;
                }
                else
                {
                    var res = await exportHandler.HandleAsync(
                        new ExportPackageCommand(sessionIds[0], outPath, platform, includeLayout, SkipInvalid: skipInvalid),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var v = res.Value;
                    object payload = context.GlobalOptions.Quiet
                        ? new { v.TargetId, v.PackagePath, v.TargetPlatform, v.IncludedLayout, skippedCount = v.SkippedItems?.Count ?? 0 }
                        : v;
                    var skippedNote = v.SkippedItems is { Count: > 0 } ? $" ({v.SkippedItems.Count} incomplete/invalid item(s) skipped)" : string.Empty;
                    CliCommandHelpers.WriteOutput(context, payload, $"Exported {v.TargetPlatform} package to '{v.PackagePath}'{skippedNote}");
                    return ExitCodes.Success;
                }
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
                if (!v.IntegrityVerified)
                {
                    return Meloberry.Domain.Kernel.Result.Failure(new Meloberry.Domain.Kernel.Error(
                        "Package.IntegrityFailed",
                        v.IntegrityError ?? "Package SHA-256 integrity verification failed.",
                        Meloberry.Domain.Kernel.ErrorType.Validation,
                        Data: payload)).ToExitCode(context.Console, context.GlobalOptions.Json);
                }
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
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg open-for-edit <mbypkgPath> [-o, --out dir] [--activate-bridge]", context.GlobalOptions.Json);

                var pkgPath = context.PositionalArgs[1];
                var res = await openForEditHandler.HandleAsync(
                    new OpenPackageForEditingCommand(
                        PackagePath: pkgPath,
                        WorkingDirectory: context.GetOptionValue("out"),
                        ActivateAgentBridge: context.HasFlag("activate-bridge"),
                        Force: context.HasFlag("force")),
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
                        title = v.Session.Title,
                        componentCount = v.Session.Components?.Count ?? 0,
                        specCount = v.Session.Components?.Sum(c => c.OrderedItems?.Count ?? 0) ?? 0,
                        v.CopiedAssetCount,
                        v.SessionJsonPath,
                        v.AgentsMdPath
                    };
                CliCommandHelpers.WriteOutput(
                    context,
                    payload,
                    $"Opened '{v.ImportedWorkspaceId}' for editing at '{v.WorkspacePath}' ({v.CopiedAssetCount} asset(s) extracted).");
                return ExitCodes.Success;
            }

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown pkg subcommand '{sub}'. Use 'export', 'inspect', 'import', or 'open-for-edit'.", context.GlobalOptions.Json);
        }
    }
}
