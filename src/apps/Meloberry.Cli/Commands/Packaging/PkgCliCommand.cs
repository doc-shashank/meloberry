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
            Usage: "pkg <export|open-for-edit> [args...]",
            Description: "Exports single-session or multi-session Course Pack .mbypkg archives, or unpacks a package for editing (inspect/import packages in Meloberry Studio).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Prerequisites: "Runs mandatory lint before export (strict by default; pass --skip-invalid to omit incomplete items).",
            Examples:
            [
                "mby pkg export Session_2026... --platform android -o ./chapter2.mbypkg --json",
                "mby pkg export Session_A Session_B --title \"Cardiology\" -o ./cardiology.mbypkg --json",
                "mby pkg open-for-edit ./chapter2.mbypkg -o ./edit_ws --activate-bridge --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ExportPackageHandler exportHandler,
        ExportCoursePackHandler exportCourseHandler,
        OpenPackageForEditingHandler openForEditHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: pkg <export|open-for-edit> ...", context.GlobalOptions.Json);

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

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown pkg subcommand '{sub}'. Use 'export' or 'open-for-edit'.", context.GlobalOptions.Json);
        }
    }
}
