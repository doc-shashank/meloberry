using System.Globalization;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class PdfCliCommand : CliCommand
{
    private const string UsageText = "pdf <status|install|index|extract|masks|text|unpack> [args...] [--workspace dir] [--json]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "include-caption", "include-captions", "obfuscate-labels",
        "emit-boxes-yaml", "emit-boxes-json", "no-signal", "no-figures", "headings-only",
        "coords", "tight-label-masks", "split-panels", "preserve-vectors", "refresh"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "confidence", "out-subdir", "assets-subdir", "provider",
        "format", "for", "pages", "pattern", "out",
        "table-format", "mask-padding", "split-level", "folder-threshold", "asset-layout", "heading"
    };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Description: "Thin WinRT-free PDF text, figure, and source-unpack facade over standalone melomg.exe.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Requires standalone melomg.exe (installed via Meloberry Suite/MELOMG installer or MELOMG_EXE). Run 'mby pdf install' to download the ONNX runtime and model.",
            OptionsHelp:
            [
                "--workspace <dir>         Target workspace directory (defaults to CWD).",
                "--confidence <0..1>       Detection confidence threshold override.",
                "--pattern <mode>          Unpack arrangement for 'pdf unpack': 'sections' (default), 'pages', or 'single'.",
                "--pages <range|all>       Page filter for 'pdf text' and 'pdf unpack' (e.g. '1-5', '2,4-6', or 'all').",
                "--no-figures              Skip figure cropping during 'pdf unpack' (extract and arrange text only).",
                "--out-subdir <subdir>     Output subdirectory inside workspace (default: assets for extract; .meloberry/sources/<slug> for unpack).",
                "--assets-subdir <subdir>  Extracted figure subdirectory inside workspace for 'pdf unpack' (default: assets/<slug>).",
                "-o, --out <file>          Write 'pdf text' output directly to a file and return compact metadata.",
                "--headings-only           Return only heading outline (page, level, text) on 'pdf text'.",
                "--format <fmt>            Image format for extract/unpack ('png'|'jpg') or text format for 'pdf text' ('markdown'|'json').",
                "--provider <directml|cpu> ONNX execution provider for 'pdf install' (default: directml).",
                "--skip-model              Skip pretrained YOLO model download during 'pdf install'.",
                "--include-caption         Expand image crop to bake caption text visually into the PNG (omit to keep caption as metadata only).",
                "--include-captions        Include figure caption text in 'pdf text' or 'pdf unpack' prose output.",
                "--obfuscate-labels        Obfuscate detected text labels on extracted figures.",
                "--emit-boxes-json         Emit Session-IR-ready normalized [0..1] 'boxes' JSON array (use --for relabel|diagram-explore).",
                "--emit-boxes-yaml         Emit legacy normalized [0..1] 'boxes:' YAML (use --for relabel|diagram-explore).",
                "--for <spec>              Target format for --emit-boxes-json / --emit-boxes-yaml: 'relabel' (default) or 'diagram-explore'.",
                "--table-format <mode>     Table output format: 'image', 'markdown', or 'both'.",
                "--coords                  Emit standalone <figure>.coords.json normalized label coordinate files.",
                "--tight-label-masks       Snap detected label mask boxes tightly to rendered ink pixels.",
                "--mask-padding <px>       Extra pixel margin around label mask boxes (default: 1).",
                "--split-panels            Split multi-panel figures (A, B, C...) into individual sub-panel crops.",
                "--preserve-vectors        Export vector-heavy diagrams/chemical schemes as crisp SVG alongside raster.",
                "--split-level <1..6>      Max heading level used to split sections during 'pdf unpack' (default: 2).",
                "--folder-threshold <1..6> Heading level below which sections group into folders during 'pdf unpack' (default: 2).",
                "--asset-layout <mode>     Asset organization for 'pdf unpack': 'assigned' (default) or 'bulk'.",
                "--heading <query>         Filter 'pdf text' or 'pdf unpack' to a specific heading substring.",
                "--refresh                 Force re-indexing on 'pdf index' instead of reusing cached MELOMG analysis.",
                "--no-signal               Suppress .meloberry/events.jsonl assets_updated emission."
            ],
            Examples:
            [
                "mby pdf status --json",
                "mby pdf install --provider directml --json",
                "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                "mby pdf text ./chapter1.pdf --headings-only --json",
                "mby pdf text ./chapter1.pdf --pages 1-5 -o ./source.md --json",
                "mby pdf index ./chapter1.pdf --workspace . --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --obfuscate-labels --emit-boxes-json --json",
                "mby pdf masks <figureId|docId#figNum> --json"
            ]))
    {
    }

    public sealed class Handler(
        IPdfFigureExtractionPort pdfExtraction,
        IWorkingDirectoryProvider workingDirectoryProvider,
        IngestPdfWithCacheHandler ingestPdfHandler,
        ExtractPdfFiguresHandler extractFiguresHandler,
        UnpackPdfHandler unpackPdfHandler) : ICommandHandler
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
                case "unpack":
                    return await HandleUnpackAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown pdf subcommand '{sub}'. Use 'status', 'install', 'index', 'extract', 'masks', 'text', or 'unpack'.",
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
                warnings = warnings.Count > 0 ? warnings : null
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

            var ingestRes = await ingestPdfHandler.HandleAsync(
                new IngestPdfWithCacheCommand(
                    PdfPath: fullPdf,
                    WorkspaceDirectory: workspace,
                    ConfidenceOverride: confidence,
                    Refresh: context.HasFlag("refresh")),
                context.CancellationToken);
            if (!ingestRes.IsSuccess)
                return ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var doc = ingestRes.Value.Summary;
            bool reusedFromVaultCache = ingestRes.Value.ReusedFromVaultCache;
            var cleanedFigures = doc.Figures
                .Select(f =>
                {
                    var (cleanCap, capReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(f.Caption);
                    var (cleanLbl, lblReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(f.Label);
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
                    reusedFromVaultCache,
                    figures = context.GlobalOptions.Quiet ? null : cleanedFigures,
                    warnings = warnings.Count > 0 ? warnings : null
                },
                $"Indexed '{doc.Title}' ({doc.DocumentId}): {doc.PageCount} page(s), {doc.FigureCount} figure(s) [{doc.InferenceEngine}]{(reusedFromVaultCache ? " (vault cache hit)" : string.Empty)}.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleExtractAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--emit-boxes-json|--emit-boxes-yaml] [--for relabel|diagram-explore] [--no-signal]", context.GlobalOptions.Json);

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
            if (format is not ("png" or "jpg"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --format '{format}'. Use 'png' or 'jpg'.", context.GlobalOptions.Json);

            var targetSpec = (context.GetOptionValue("for") ?? "relabel").Trim().ToLowerInvariant();
            if (targetSpec is not ("relabel" or "diagram-explore"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --for '{targetSpec}'. Use 'relabel' or 'diagram-explore'.", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            bool emitBoxesYaml = context.HasFlag("emit-boxes-yaml");
            bool emitBoxesJson = context.HasFlag("emit-boxes-json");
            bool obfuscateLabels = context.HasFlag("obfuscate-labels");
            bool detectLabelsOnly = (emitBoxesYaml || emitBoxesJson) && !obfuscateLabels;

            int? maskPaddingPx = null;
            var rawMaskPad = context.GetOptionValue("mask-padding");
            if (!string.IsNullOrWhiteSpace(rawMaskPad))
            {
                if (!int.TryParse(rawMaskPad, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPad) || parsedPad < 0 || parsedPad > 64)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --mask-padding '{rawMaskPad}'. Provide an integer between 0 and 64.", context.GlobalOptions.Json);
                maskPaddingPx = parsedPad;
            }

            var tableFormat = context.GetOptionValue("table-format");
            if (!string.IsNullOrWhiteSpace(tableFormat) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("image", StringComparison.Ordinal) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("markdown", StringComparison.Ordinal) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("both", StringComparison.Ordinal))
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --table-format '{tableFormat}'. Use 'image', 'markdown', or 'both'.", context.GlobalOptions.Json);
            }

            var extractRes = await extractFiguresHandler.HandleAsync(
                new ExtractPdfFiguresCommand(
                    WorkspaceDirectory: workspace,
                    PdfPath: resolvedTarget,
                    Selectors: selectors,
                    OutputSubdirectory: outSubdir,
                    Format: format,
                    IncludeCaption: context.HasFlag("include-caption"),
                    ObfuscateAllLabels: obfuscateLabels,
                    IncludeMetadata: detectLabelsOnly || obfuscateLabels,
                    ConfidenceThreshold: confidence,
                    Source: "cli",
                    EmitSignal: false,
                    SuppressSignal: context.HasFlag("no-signal"),
                    RetainDatabase: true,
                    DetectLabelsMetadataOnly: detectLabelsOnly,
                    TableFormat: tableFormat,
                    EmitCoords: context.HasFlag("coords"),
                    TightLabelMasks: context.HasFlag("tight-label-masks"),
                    MaskPaddingPx: maskPaddingPx,
                    SplitPanels: context.HasFlag("split-panels"),
                    PreserveVectors: context.HasFlag("preserve-vectors")),
                context.CancellationToken);

            if (!extractRes.IsSuccess)
                return extractRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            bool includeNotes = targetSpec == "diagram-explore";
            bool verbose = context.GlobalOptions.Verbose;
            var extracted = extractRes.Value;
            var artifacts = extracted.Figures
                .Select(fig =>
                {
                    var (cleanCap, capReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(fig.Caption);
                    var (cleanLbl, lblReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(fig.Label);
                    var cleanMasks = fig.Masks?
                        .Select(m =>
                        {
                            var (cleanMaskLbl, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText);
                            return m with { LabelText = cleanMaskLbl };
                        })
                        .ToList();
                    bool maskReview = fig.Masks?.Any(m => PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).NeedsReview) == true;
                    string? boxesYaml = emitBoxesYaml && cleanMasks is { Count: > 0 }
                        ? FormatBoxesYaml(cleanMasks, includeNoteStubs: includeNotes)
                        : null;
                    IReadOnlyList<object>? boxes = emitBoxesJson && cleanMasks is { Count: > 0 }
                        ? FormatBoxesJson(cleanMasks, includeNoteStubs: includeNotes)
                        : null;

                    bool includeRawMasks = verbose ||
                        (!emitBoxesJson && !emitBoxesYaml && string.IsNullOrWhiteSpace(fig.MasksPath) && cleanMasks is { Count: > 0 });

                    return new
                    {
                        fig.FigureId,
                        fig.PageNumber,
                        fig.ImagePath,
                        fig.MasksPath,
                        fig.Category,
                        fig.OutputMarkdownPath,
                        fig.CoordsJsonPath,
                        fig.VectorSvgPath,
                        fig.ParentFigureId,
                        fig.PanelLabel,
                        fig.PixelWidth,
                        fig.PixelHeight,
                        caption = cleanCap,
                        label = cleanLbl,
                        fig.FigureNumber,
                        maskCount = cleanMasks?.Count ?? 0,
                        masks = includeRawMasks ? cleanMasks : null,
                        needsReview = capReview || lblReview || maskReview,
                        boxes,
                        boxesYaml
                    };
                })
                .ToList();

            if (artifacts.Any(a => a.needsReview))
                warnings.Add("Extracted caption or mask label text may contain PDF ligature/OCR glitches (needsReview: true). Proofread before embedding.");
            if ((emitBoxesYaml || emitBoxesJson) && artifacts.Any(a => a.maskCount == 0))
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
            else if (emitBoxesJson)
            {
                var jsonBlocks = artifacts
                    .Where(a => a.boxes is { Count: > 0 })
                    .Select(a => $"// {a.ImagePath}\n{JsonSerializer.Serialize(a.boxes, MeloberryJsonOptions.IndentedCamelCase)}");
                var joinedJson = string.Join("\n", jsonBlocks);
                if (!string.IsNullOrWhiteSpace(joinedJson))
                    textSummary = $"{textSummary}\n\n{joinedJson}";
            }

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    workspacePath = extracted.WorkspaceDirectory,
                    extractedCount = artifacts.Count,
                    changedAssets = verbose ? extracted.ChangedRelativePaths : null,
                    artifacts,
                    signalPath = extracted.SignalFilePath,
                    warnings = warnings.Count > 0 ? warnings : null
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

            var res = await pdfExtraction.AutoMaskFigureAsync(context.PositionalArgs[1].Trim(), ct: context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    figureId = context.PositionalArgs[1].Trim(),
                    masks = res.Value,
                    warnings = warnings.Count > 0 ? warnings : null
                },
                $"Detected {res.Value.Count} mask box(es) for '{context.PositionalArgs[1].Trim()}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleTextAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf text <pdfPath|docId> [--pages 1-5|all] [--format markdown|json] [--headings-only] [--include-captions] [-o file]", context.GlobalOptions.Json);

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
            bool headingsOnly = context.HasFlag("headings-only");
            bool includeCaptions = context.HasFlag("include-captions");
            var outFile = context.GetOptionValue("out");
            var rawFormat = context.GetOptionValue("format");
            var requestedFormat = (rawFormat ?? "markdown").Trim().ToLowerInvariant();
            if (requestedFormat is not ("markdown" or "json"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --format '{requestedFormat}'. Use 'markdown' or 'json'.", context.GlobalOptions.Json);

            var melomgFormat = headingsOnly ? "json" : requestedFormat;
            var headingQuery = context.GetOptionValue("heading");
            var res = await pdfExtraction.ExtractTextAsync(resolvedTarget, pages, melomgFormat, includeCaptions, headingQuery: headingQuery, ct: context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            if (headingsOnly)
            {
                var headingItems = (v.Blocks ?? [])
                    .Where(b => string.Equals(b.Kind, "heading", StringComparison.OrdinalIgnoreCase) || b.HeadingLevel.HasValue)
                    .Select(b =>
                    {
                        var (clean, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(b.Text);
                        return new
                        {
                            pageNumber = b.PageNumber,
                            level = b.HeadingLevel ?? 1,
                            text = (clean ?? string.Empty).Trim()
                        };
                    })
                    .Where(h => !string.IsNullOrWhiteSpace(h.text))
                    .ToList();

                var tocMd = headingItems.Count > 0
                    ? string.Join('\n', headingItems.Select(h => $"{new string('#', Math.Clamp(h.level, 1, 6))} {h.text} (p.{h.pageNumber})"))
                    : "No headings detected.";

                string? writtenPath = null;
                if (!string.IsNullOrWhiteSpace(outFile))
                {
                    writtenPath = await WriteTextOutputFileAsync(
                        outFile,
                        string.Equals(rawFormat, "json", StringComparison.OrdinalIgnoreCase)
                            ? JsonSerializer.Serialize(headingItems, MeloberryJsonOptions.IndentedCamelCase) + "\n"
                            : tocMd + "\n",
                        context.CancellationToken);
                }

                CliCommandHelpers.WriteOutput(
                    context,
                    new
                    {
                        v.DocumentId,
                        v.SourcePdfPath,
                        v.PageCount,
                        format = "headings",
                        headingCount = headingItems.Count,
                        v.FromCache,
                        outputPath = writtenPath,
                        headings = writtenPath is null ? headingItems : null,
                        warnings = warnings.Count > 0 ? warnings : null
                    },
                    writtenPath is not null
                        ? $"Wrote {headingItems.Count} heading(s) to '{writtenPath}'."
                        : tocMd);
                return ExitCodes.Success;
            }

            if (!string.IsNullOrWhiteSpace(outFile))
            {
                var fileBody = requestedFormat == "json"
                    ? JsonSerializer.Serialize(v.Blocks ?? [], MeloberryJsonOptions.IndentedCamelCase) + "\n"
                    : (v.Markdown ?? string.Empty);
                var writtenPath = await WriteTextOutputFileAsync(outFile, fileBody, context.CancellationToken);

                CliCommandHelpers.WriteOutput(
                    context,
                    new
                    {
                        v.DocumentId,
                        v.SourcePdfPath,
                        v.PageCount,
                        format = requestedFormat,
                        v.BlockCount,
                        v.HeadingCount,
                        v.ParagraphCount,
                        v.FromCache,
                        outputPath = writtenPath,
                        warnings = warnings.Count > 0 ? warnings : null
                    },
                    $"Wrote {v.BlockCount} block(s) ({v.HeadingCount} heading(s), {v.ParagraphCount} paragraph(s)) to '{writtenPath}'.");
                return ExitCodes.Success;
            }

            bool verbose = context.GlobalOptions.Verbose;
            bool includeMarkdown = verbose || requestedFormat == "markdown";
            bool includeBlocks = verbose || requestedFormat == "json";

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    v.DocumentId,
                    v.SourcePdfPath,
                    v.PageCount,
                    format = requestedFormat,
                    v.BlockCount,
                    v.HeadingCount,
                    v.ParagraphCount,
                    v.FromCache,
                    markdown = includeMarkdown ? v.Markdown : null,
                    blocks = includeBlocks ? v.Blocks : null,
                    warnings = warnings.Count > 0 ? warnings : null
                },
                v.Markdown ?? $"Extracted {v.BlockCount} block(s) ({v.HeadingCount} heading(s), {v.ParagraphCount} paragraph(s)).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleUnpackAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: mby pdf unpack <pdfPath> [--workspace dir] [--pattern sections|pages|single] [--pages 1-5|all] [--no-figures] [--obfuscate-labels] [--include-captions] [--out-subdir dir] [--assets-subdir dir] [--format png|jpg] [--confidence 0..1] [--no-signal]",
                    context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            var (gateErr, runtimeWarnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            int splitLevel = 2;
            var rawSplitLevel = context.GetOptionValue("split-level");
            if (!string.IsNullOrWhiteSpace(rawSplitLevel) &&
                (!int.TryParse(rawSplitLevel, NumberStyles.Integer, CultureInfo.InvariantCulture, out splitLevel) || splitLevel < 1 || splitLevel > 6))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --split-level '{rawSplitLevel}'. Provide an integer between 1 and 6.", context.GlobalOptions.Json);

            int folderThreshold = 2;
            var rawFolderThreshold = context.GetOptionValue("folder-threshold");
            if (!string.IsNullOrWhiteSpace(rawFolderThreshold) &&
                (!int.TryParse(rawFolderThreshold, NumberStyles.Integer, CultureInfo.InvariantCulture, out folderThreshold) || folderThreshold < 1 || folderThreshold > 6))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --folder-threshold '{rawFolderThreshold}'. Provide an integer between 1 and 6.", context.GlobalOptions.Json);

            int? maskPaddingPx = null;
            var rawMaskPad = context.GetOptionValue("mask-padding");
            if (!string.IsNullOrWhiteSpace(rawMaskPad))
            {
                if (!int.TryParse(rawMaskPad, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPad) || parsedPad < 0 || parsedPad > 64)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --mask-padding '{rawMaskPad}'. Provide an integer between 0 and 64.", context.GlobalOptions.Json);
                maskPaddingPx = parsedPad;
            }

            var command = new UnpackPdfCommand(
                PdfPath: context.PositionalArgs[1].Trim(),
                WorkspaceDirectory: workspace,
                Pattern: context.GetOptionValue("pattern") ?? "sections",
                Pages: context.GetOptionValue("pages"),
                SourcesSubdirectory: context.GetOptionValue("out-subdir"),
                AssetsSubdirectory: context.GetOptionValue("assets-subdir"),
                SkipFigures: context.HasFlag("no-figures"),
                IncludeCaptions: context.HasFlag("include-captions"),
                ObfuscateLabels: context.HasFlag("obfuscate-labels"),
                Format: context.GetOptionValue("format") ?? "png",
                ConfidenceThreshold: confidence,
                SuppressSignal: context.HasFlag("no-signal"),
                Source: "cli",
                SplitLevel: splitLevel,
                FolderThreshold: folderThreshold,
                HeadingQuery: context.GetOptionValue("heading"),
                AssetLayout: context.GetOptionValue("asset-layout") ?? "assigned",
                TableFormat: context.GetOptionValue("table-format") ?? "both",
                EmitCoords: context.HasFlag("coords"),
                TightLabelMasks: context.HasFlag("tight-label-masks"),
                MaskPaddingPx: maskPaddingPx,
                SplitPanels: context.HasFlag("split-panels"),
                PreserveVectors: context.HasFlag("preserve-vectors"));

            var unpackRes = await unpackPdfHandler.HandleAsync(command, context.CancellationToken);
            if (!unpackRes.IsSuccess)
                return unpackRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = unpackRes.Value;
            var allWarnings = new List<string>(runtimeWarnings);
            if (v.Warnings is { Count: > 0 })
            {
                foreach (var w in v.Warnings)
                {
                    if (!allWarnings.Contains(w, StringComparer.Ordinal))
                        allWarnings.Add(w);
                }
            }

            object jsonPayload = context.GlobalOptions.Quiet
                ? new
                {
                    v.DocumentId,
                    v.Title,
                    v.SourcePdfPath,
                    v.WorkspacePath,
                    v.Pattern,
                    v.PageCount,
                    v.ManifestPath,
                    v.IndexPath,
                    v.SourcesDirectory,
                    v.AssetsDirectory,
                    v.SectionCount,
                    v.FigureCount,
                    v.TotalWords,
                    v.ApproximateTokens,
                    v.SignalPath,
                    warnings = allWarnings.Count > 0 ? allWarnings : null
                }
                : v with { Warnings = allWarnings.Count > 0 ? allWarnings : null };

            CliCommandHelpers.WriteOutput(context, jsonPayload, FormatUnpackSummary(v));
            return ExitCodes.Success;
        }

        private static string FormatUnpackSummary(UnpackPdfResponse r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Unpacked '{r.Title}' ({r.DocumentId}) using pattern '{r.Pattern}': {r.SectionCount} section(s), {r.FigureCount} figure(s), ~{r.ApproximateTokens} tokens.");
            sb.AppendLine($"  Index:    {r.IndexPath}");
            sb.AppendLine($"  Manifest: {r.ManifestPath}");
            if (!string.IsNullOrWhiteSpace(r.AssetsDirectory))
                sb.AppendLine($"  Assets:   {r.AssetsDirectory}");
            foreach (var s in r.Sections)
            {
                var pages = s.PageStart == s.PageEnd ? $"p.{s.PageStart}" : $"pp.{s.PageStart}-{s.PageEnd}";
                var figCount = s.Figures?.Count ?? 0;
                sb.AppendLine($"  - [{s.Index:D2}] ({pages}, ~{s.ApproximateTokens} tok, {figCount} fig) {s.Title} -> {s.FilePath}");
            }
            return sb.ToString().TrimEnd();
        }

        private static async Task<string> WriteTextOutputFileAsync(string rawPath, string content, CancellationToken ct)
        {
            var fullPath = Path.GetFullPath(rawPath.Trim());
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(false), ct);
            return fullPath;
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

        private static IReadOnlyList<object> FormatBoxesJson(IReadOnlyList<NormalizedMaskBoxDto> masks, bool includeNoteStubs)
        {
            var list = new List<object>(masks.Count);
            foreach (var m in masks)
            {
                var label = m.LabelText ?? $"Label {m.Index + 1}";
                double[] rect =
                [
                    Math.Round(m.X, 4),
                    Math.Round(m.Y, 4),
                    Math.Round(m.Width, 4),
                    Math.Round(m.Height, 4)
                ];
                if (includeNoteStubs)
                    list.Add(new { label, rect, note = $"Describe {label}." });
                else
                    list.Add(new { label, rect });
            }
            return list;
        }

        private static string FormatBoxesYaml(IReadOnlyList<NormalizedMaskBoxDto> masks, bool includeNoteStubs)
        {
            var sb = new StringBuilder();
            sb.AppendLine("boxes:");
            foreach (var m in masks)
            {
                var label = EscapeYamlDoubleQuoted(m.LabelText ?? $"Label {m.Index + 1}");
                sb.AppendLine($"  - label: \"{label}\"");
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"    rect: [{m.X:0.####}, {m.Y:0.####}, {m.Width:0.####}, {m.Height:0.####}]"));
                if (includeNoteStubs)
                    sb.AppendLine($"    note: \"Describe {label}.\"");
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
