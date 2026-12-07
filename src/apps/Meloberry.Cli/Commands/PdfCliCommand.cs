using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Cli.Commands;

public sealed class PdfCliCommand : CliCommand
{
    private const string UsageText = "pdf <status|install|index|extract|masks|text> [args...] [--workspace dir] [--json]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "include-caption", "include-captions", "obfuscate-labels", "emit-relabel-yaml", "emit-boxes-yaml", "no-signal"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "confidence", "out-subdir", "provider", "format", "for", "pages"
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
                "--include-caption       Expand image crop to bake caption text visually into the PNG (omit to keep caption as metadata only).",
                "--obfuscate-labels      Obfuscate detected text labels on extracted figures.",
                "--emit-boxes-yaml       Emit ready-to-paste normalized [0..1] 'boxes:' YAML (use --for relabel|diagram-explore; alias: --emit-relabel-yaml).",
                "--for <spec>            Target format for --emit-boxes-yaml: 'relabel' (default) or 'diagram-explore' (includes 'note:' stubs).",
                "--no-signal             Suppress .meloberry/events.jsonl assets_updated emission."
            ],
            Examples:
            [
                "mby pdf status --json",
                "mby pdf install --provider directml --json",
                "mby pdf index ./chapter1.pdf --workspace . --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --obfuscate-labels --emit-boxes-yaml --json",
                "mby pdf masks <figureId|docId#figNum> --json"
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
                case "text":
                    return await HandleTextAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown pdf subcommand '{sub}'. Use 'status', 'install', 'index', 'extract', 'masks', or 'text'.",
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
            var cleanedFigures = doc.Figures
                .Select(f =>
                {
                    var (cleanCap, capReview) = NormalizeLigaturesAndCheckReview(f.Caption);
                    var (cleanLbl, lblReview) = NormalizeLigaturesAndCheckReview(f.Label);
                    return new
                    {
                        f.Index,
                        f.FigureId,
                        f.FigureNumber,
                        f.PageNumber,
                        f.Category,
                        label = cleanLbl ?? f.Label,
                        caption = cleanCap,
                        needsReview = capReview || lblReview
                    };
                })
                .ToList();
            if (cleanedFigures.Any(f => f.needsReview))
                warnings.Add("One or more extracted captions/labels contain possible PDF ligature or OCR glitches (flagged with needsReview: true). Proofread before embedding.");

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
                    doc.Vocab,
                    doc.Anomalies,
                    doc.SuspectPages,
                    figures = cleanedFigures,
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

            bool emitBoxesYaml = context.HasFlag("emit-relabel-yaml") || context.HasFlag("emit-boxes-yaml");
            bool obfuscateLabels = context.HasFlag("obfuscate-labels");
            bool detectLabelsOnly = emitBoxesYaml && !obfuscateLabels;

            var extractRes = await extractFiguresHandler.HandleAsync(
                new ExtractPdfFiguresCommand(
                    WorkspaceDirectory: workspace,
                    PdfPath: resolvedTarget,
                    Selectors: selectors,
                    OutputSubdirectory: outSubdir,
                    Format: format,
                    IncludeCaption: context.HasFlag("include-caption"),
                    ObfuscateAllLabels: obfuscateLabels,
                    IncludeMetadata: detectLabelsOnly,
                    ConfidenceThreshold: confidence,
                    Source: "cli",
                    EmitSignal: false,
                    SuppressSignal: context.HasFlag("no-signal"),
                    RetainDatabase: true,
                    DetectLabelsMetadataOnly: detectLabelsOnly),
                context.CancellationToken);

            if (!extractRes.IsSuccess)
                return extractRes.ToExitCode(context.Console, context.GlobalOptions.Json);
            var targetSpec = (context.GetOptionValue("for") ?? "relabel").Trim().ToLowerInvariant();
            if (targetSpec is not ("relabel" or "diagram-explore"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --for '{targetSpec}'. Use 'relabel' or 'diagram-explore'.", context.GlobalOptions.Json);

            bool includeNotes = targetSpec == "diagram-explore";
            var extracted = extractRes.Value;
            var artifacts = extracted.Figures
                .Select(fig =>
                {
                    var (cleanCap, capReview) = NormalizeLigaturesAndCheckReview(fig.Caption);
                    var (cleanLbl, lblReview) = NormalizeLigaturesAndCheckReview(fig.Label);
                    var cleanMasks = fig.Masks?
                        .Select(m =>
                        {
                            var (cleanMaskLbl, _) = NormalizeLigaturesAndCheckReview(m.LabelText);
                            return m with { LabelText = cleanMaskLbl };
                        })
                        .ToList();
                    bool maskReview = fig.Masks?.Any(m => NormalizeLigaturesAndCheckReview(m.LabelText).NeedsReview) == true;
                    string? relabelYaml = emitBoxesYaml && cleanMasks is { Count: > 0 }
                        ? FormatBoxesYaml(cleanMasks, includeNoteStubs: false)
                        : null;
                    string? diagramExploreYaml = emitBoxesYaml && cleanMasks is { Count: > 0 }
                        ? FormatBoxesYaml(cleanMasks, includeNoteStubs: true)
                        : null;
                    string? boxesYaml = includeNotes ? diagramExploreYaml : relabelYaml;

                    return new
                    {
                        fig.FigureId,
                        fig.PageNumber,
                        fig.ImagePath,
                        fig.MasksPath,
                        fig.PixelWidth,
                        fig.PixelHeight,
                        caption = cleanCap,
                        label = cleanLbl,
                        fig.FigureNumber,
                        masks = cleanMasks,
                        needsReview = capReview || lblReview || maskReview,
                        relabelYaml,
                        diagramExploreYaml,
                        boxesYaml
                    };
                })
                .ToList();

            if (artifacts.Any(a => a.needsReview))
                warnings.Add("Extracted caption or mask label text may contain PDF ligature/OCR glitches (needsReview: true). Proofread before embedding.");
            if (emitBoxesYaml && artifacts.Any(a => a.masks is not { Count: > 0 }))
                warnings.Add("No vector PDF text labels were detected inside one or more extracted figures (likely rasterized bitmap images). Author normalized [0..1] boxes manually using rect: [x, y, w, h].");

            var textSummary = $"Extracted {artifacts.Count} figure(s) into '{outSubdir}'.";
            if (emitBoxesYaml)
            {
                var yamlBlocks = artifacts
                    .Where(a => !string.IsNullOrWhiteSpace(a.boxesYaml))
                    .Select(a => $"# {a.ImagePath}\n{a.boxesYaml}");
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

        private async Task<int> HandleTextAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf text <pdfPath|docId> [--pages 1-5|all] [--format markdown|json] [--include-captions]", context.GlobalOptions.Json);

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var rawTarget = context.PositionalArgs[1].Trim();
            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            var resolvedTarget = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (Directory.Exists(workspace) && File.Exists(Path.Combine(workspace, rawTarget))
                    ? Path.GetFullPath(Path.Combine(workspace, rawTarget))
                    : rawTarget);

            var pages = context.GetOptionValue("pages");
            var format = (context.GetOptionValue("format") ?? (context.GlobalOptions.Json ? "json" : "markdown")).Trim().ToLowerInvariant();
            bool includeCaptions = context.HasFlag("include-captions") || context.HasFlag("include-caption");

            var res = await pdfExtraction.ExtractTextAsync(resolvedTarget, pages, format, includeCaptions, context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    v.DocumentId,
                    v.SourcePdfPath,
                    v.PageCount,
                    v.Format,
                    v.BlockCount,
                    v.HeadingCount,
                    v.ParagraphCount,
                    v.FromCache,
                    v.Markdown,
                    v.Blocks,
                    warnings
                },
                v.Markdown ?? $"Extracted {v.BlockCount} block(s) ({v.HeadingCount} heading(s), {v.ParagraphCount} paragraph(s)).");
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

        private static string FormatBoxesYaml(IReadOnlyList<NormalizedMaskBoxDto> masks, bool includeNoteStubs)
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
                if (includeNoteStubs)
                    sb.AppendLine($"    note: \"Describe {label}.\"");
            }
            return sb.ToString().TrimEnd();
        }

        private static readonly System.Text.RegularExpressions.Regex SuspiciousLigatureRegex =
            new(@"\b[a-z]*f(?:[bcdfghjkmnpqrstvwxz]{2,}|br|c(?:i|e)|w\b)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static (string? Text, bool NeedsReview) NormalizeLigaturesAndCheckReview(string? raw)
        {
            if (string.IsNullOrEmpty(raw))
                return (raw, false);

            var normalized = raw
                .Replace("\uFB00", "ff", StringComparison.Ordinal)
                .Replace("\uFB01", "fi", StringComparison.Ordinal)
                .Replace("\uFB02", "fl", StringComparison.Ordinal)
                .Replace("\uFB03", "ffi", StringComparison.Ordinal)
                .Replace("\uFB04", "ffl", StringComparison.Ordinal)
                .Replace("\uFB05", "st", StringComparison.Ordinal)
                .Replace("\uFB06", "st", StringComparison.Ordinal);

            bool changed = !string.Equals(normalized, raw, StringComparison.Ordinal);
            bool suspicious = SuspiciousLigatureRegex.IsMatch(normalized);
            return (normalized, changed || suspicious);
        }

        private static string EscapeYamlDoubleQuoted(string raw) =>
            raw.Replace("\\", "\\\\", StringComparison.Ordinal)
               .Replace("\"", "\\\"", StringComparison.Ordinal)
               .Replace("\r", "\\r", StringComparison.Ordinal)
               .Replace("\n", "\\n", StringComparison.Ordinal)
               .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}
