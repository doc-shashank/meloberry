using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Cli.Commands;

public sealed class PdfCliCommand : CliCommand
{
    private const string UsageText = "pdf <status|install|index|extract|masks> [args...] [--workspace dir] [--json]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "include-caption", "obfuscate-labels", "emit-relabel-yaml", "no-signal"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "confidence", "out-subdir", "provider", "format"
    };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Description: "Thin WinRT-free PDF figure extraction facade over standalone melomg.exe.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Requires standalone melomg.exe (installed via Meloberry Suite/MELOMG installer or MELOMG_EXE). Run 'mby pdf install' to download the ONNX runtime and model.",
            OptionsHelp:
            [
                "--workspace <dir>       Target workspace directory (defaults to CWD).",
                "--confidence <0..1>     Detection confidence threshold override.",
                "--out-subdir <subdir>   Output subdirectory inside workspace (default: assets).",
                "--format <png|jpg>      Output image format for extract (default: png).",
                "--provider <directml|cpu>  ONNX execution provider for 'pdf install' (default: directml).",
                "--skip-model            Skip pretrained YOLO model download during 'pdf install'.",
                "--include-caption       Include figure caption region when extracting.",
                "--obfuscate-labels      Obfuscate detected text labels on extracted figures.",
                "--emit-relabel-yaml     Include ready-to-paste 'boxes:' YAML formatted from detected masks.",
                "--no-signal             Suppress .meloberry/events.jsonl assets_updated emission."
            ],
            Examples:
            [
                "mby pdf status --json",
                "mby pdf install --provider directml --json",
                "mby pdf index ./chapter1.pdf --workspace . --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --json",
                "mby pdf masks fig_abc123 --json"
            ]))
    {
    }

    public sealed class Handler(
        IPdfFigureExtractionPort pdfExtraction,
        IWorkingDirectoryProvider workingDirectoryProvider,
        ExtractPdfFiguresHandler extractFiguresHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Usage: {UsageText}",
                    context.GlobalOptions.Json);
            }

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "status":
                    return await HandleStatusAsync(context);
                case "install":
                    return await HandleInstallAsync(context);
                case "index":
                    return await HandleIndexAsync(context);
                case "extract":
                    return await HandleExtractAsync(context);
                case "masks":
                    return await HandleMasksAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown pdf subcommand '{sub}'. Use 'status', 'install', 'index', 'extract', or 'masks'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleStatusAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[1]}' for 'pdf status'.",
                    context.GlobalOptions.Json,
                    hint: "Usage: mby pdf status [--json]");

            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return statusRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = statusRes.Value;
            var melomgInstalled = pdfExtraction.IsAvailable &&
                !string.Equals(status.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
            var runtimeReady = melomgInstalled && status.IsInstalled && status.PretrainedModelInstalled;
            var warnings = BuildWarnings(melomgInstalled, status);

            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }

            var payload = new
            {
                melomgInstalled,
                melomgRuntimeReady = runtimeReady,
                status.IsInstalled,
                status.InstalledProvider,
                status.ActiveInferenceEngine,
                status.InstalledVersion,
                status.RuntimeDirectory,
                status.ActiveModelName,
                status.PretrainedModelInstalled,
                status.TotalInstalledBytes,
                status.DiagnosticMessage,
                warnings
            };

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"MELOMG: {(melomgInstalled ? "installed" : "missing")} | Runtime: {(runtimeReady ? $"ready ({status.InstalledProvider})" : "not downloaded")} | Engine: {status.ActiveInferenceEngine}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleInstallAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[1]}' for 'pdf install'.",
                    context.GlobalOptions.Json,
                    hint: "Use '--provider <cpu|directml|cuda>'");

            var provider = context.GetOptionValue("provider") ?? "directml";
            bool includeModel = !context.HasFlag("skip-model");

            Action<string>? onProgress = context.GlobalOptions.Json
                ? null
                : line => context.Console.Error.WriteLine(line);

            var res = await pdfExtraction.EnsureRuntimeAsync(provider, includeModel, onProgress, context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = res.Value;
            var runtimeReady = status.IsInstalled && status.PretrainedModelInstalled;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    melomgInstalled = true,
                    melomgRuntimeReady = runtimeReady,
                    status.IsInstalled,
                    status.InstalledProvider,
                    status.ActiveInferenceEngine,
                    status.PretrainedModelInstalled,
                    status.RuntimeDirectory
                },
                $"MELOMG runtime setup finished ({status.InstalledProvider}, modelInstalled={status.PretrainedModelInstalled}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleIndexAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf index <pdfPath> [--workspace dir] [--confidence 0..1]", context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            var rawPdf = context.PositionalArgs[1].Trim();
            var fullPdf = File.Exists(rawPdf)
                ? Path.GetFullPath(rawPdf)
                : (Path.IsPathRooted(rawPdf)
                    ? Path.GetFullPath(rawPdf)
                    : Path.GetFullPath(Path.Combine(workspace, rawPdf)));

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var ingestRes = await pdfExtraction.IngestPdfAsync(fullPdf, workspace, confidence, context.CancellationToken);
            if (!ingestRes.IsSuccess)
                return ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var doc = ingestRes.Value;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    doc.DocumentId,
                    doc.Title,
                    doc.WorkspaceDirectory,
                    doc.PageCount,
                    doc.FigureCount,
                    doc.ModelName,
                    doc.InferenceEngine,
                    doc.Figures,
                    warnings
                },
                $"Indexed '{doc.Title}' ({doc.DocumentId}): {doc.PageCount} page(s), {doc.FigureCount} figure(s) [{doc.InferenceEngine}].");
            return ExitCodes.Success;
        }

        private async Task<int> HandleExtractAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--no-signal]", context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            var outSubdir = (context.GetOptionValue("out-subdir") ?? "assets").Trim();
            if (!PathConfinement.TryResolveInside(workspace, outSubdir, out _))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Output subdirectory '{outSubdir}' must stay inside the active workspace.", context.GlobalOptions.Json);

            var rawTarget = context.PositionalArgs[1].Trim();
            var resolvedTarget = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (File.Exists(Path.Combine(workspace, rawTarget)) ? Path.GetFullPath(Path.Combine(workspace, rawTarget)) : rawTarget);

            var selectors = context.PositionalArgs.Skip(2).ToList();
            var format = (context.GetOptionValue("format") ?? "png").Trim().ToLowerInvariant();
            if (format is not ("png" or "jpg" or "jpeg"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --format '{format}'. Use 'png' or 'jpg'.", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var extractRes = await extractFiguresHandler.HandleAsync(
                new ExtractPdfFiguresCommand(
                    WorkspaceDirectory: workspace,
                    PdfPath: resolvedTarget,
                    Selectors: selectors,
                    OutputSubdirectory: outSubdir,
                    Format: format,
                    IncludeCaption: context.HasFlag("include-caption"),
                    ObfuscateAllLabels: context.HasFlag("obfuscate-labels"),
                    ConfidenceThreshold: confidence,
                    Source: "cli",
                    EmitSignal: false,
                    SuppressSignal: context.HasFlag("no-signal")),
                context.CancellationToken);

            if (!extractRes.IsSuccess)
                return extractRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            bool emitRelabelYaml = context.HasFlag("emit-relabel-yaml");
            var extracted = extractRes.Value;
            var artifacts = extracted.Figures
                .Select(fig => new
                {
                    fig.FigureId,
                    fig.PageNumber,
                    fig.ImagePath,
                    fig.MasksPath,
                    fig.PixelWidth,
                    fig.PixelHeight,
                    fig.Caption,
                    fig.Label,
                    fig.FigureNumber,
                    fig.Masks,
                    relabelYaml = emitRelabelYaml && fig.Masks is { Count: > 0 }
                        ? FormatRelabelBoxesYaml(fig.Masks)
                        : null
                })
                .ToList();

            var textSummary = $"Extracted {artifacts.Count} figure(s) into '{outSubdir}'.";
            if (emitRelabelYaml)
            {
                var yamlBlocks = artifacts
                    .Where(a => !string.IsNullOrWhiteSpace(a.relabelYaml))
                    .Select(a => $"# {a.ImagePath}\n{a.relabelYaml}");
                var joinedYaml = string.Join("\n", yamlBlocks);
                if (!string.IsNullOrWhiteSpace(joinedYaml))
                    textSummary = $"{textSummary}\n\n{joinedYaml}";
            }

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    workspacePath = extracted.WorkspaceDirectory,
                    extractedCount = artifacts.Count,
                    changedAssets = extracted.ChangedRelativePaths,
                    artifacts,
                    signalPath = extracted.SignalFilePath,
                    warnings
                },
                textSummary);
            return ExitCodes.Success;
        }

        private async Task<int> HandleMasksAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks <figureId>", context.GlobalOptions.Json);

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var res = await pdfExtraction.AutoMaskFigureAsync(context.PositionalArgs[1].Trim(), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    figureId = context.PositionalArgs[1].Trim(),
                    masks = res.Value,
                    warnings
                },
                $"Detected {res.Value.Count} mask box(es) for '{context.PositionalArgs[1].Trim()}'.");
            return ExitCodes.Success;
        }

        private async Task<(Result? GateError, List<string> Warnings)> CheckRuntimeWarningsAsync(CliInvocationContext context)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return (Result.Failure(statusRes.Error!), []);

            var status = statusRes.Value;
            var melomgInstalled = pdfExtraction.IsAvailable &&
                !string.Equals(status.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);

            if (!melomgInstalled)
            {
                return (Result.Failure(new Error(
                    "Melomg.NotInstalled",
                    "Standalone melomg.exe was not found. Install MELOMG or set MELOMG_EXE.",
                    ErrorType.NotFound)), []);
            }

            var warnings = BuildWarnings(melomgInstalled, status);
            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }
            return (null, warnings);
        }

        private static List<string> BuildWarnings(bool melomgInstalled, PdfRuntimeStatusDto status)
        {
            var warnings = new List<string>();
            if (!melomgInstalled)
            {
                warnings.Add(string.IsNullOrWhiteSpace(status.DiagnosticMessage)
                    ? "Standalone melomg.exe is not installed."
                    : status.DiagnosticMessage);
                return warnings;
            }

            if (!status.IsInstalled || !status.PretrainedModelInstalled)
            {
                warnings.Add("MELOMG ONNX runtime/model is not downloaded yet. Run 'mby pdf install' to download it for accurate figure detection.");
            }
            return warnings;
        }

        private bool TryResolveExistingWorkspace(CliInvocationContext context, out string workspace, out int? errorExit)
        {
            workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            if (!workingDirectoryProvider.DirectoryExists(workspace))
            {
                errorExit = Result.Failure(new Error("Draft.WorkspaceNotFound", $"Workspace '{workspace}' does not exist.", ErrorType.NotFound))
                    .ToExitCode(context.Console, context.GlobalOptions.Json);
                return false;
            }

            errorExit = null;
            return true;
        }

        private static string FormatRelabelBoxesYaml(IReadOnlyList<NormalizedMaskBoxDto> masks)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("boxes:");
            foreach (var m in masks)
            {
                var label = EscapeYamlDoubleQuoted(m.LabelText ?? $"Label {m.Index + 1}");
                sb.AppendLine($"  - label: \"{label}\"");
                sb.AppendLine(string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"    rect: [{m.X:0.####}, {m.Y:0.####}, {m.Width:0.####}, {m.Height:0.####}]"));
            }
            return sb.ToString().TrimEnd();
        }

        private static string EscapeYamlDoubleQuoted(string raw) =>
            raw.Replace("\\", "\\\\", StringComparison.Ordinal)
               .Replace("\"", "\\\"", StringComparison.Ordinal)
               .Replace("\r", "\\r", StringComparison.Ordinal)
               .Replace("\n", "\\n", StringComparison.Ordinal)
               .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}
