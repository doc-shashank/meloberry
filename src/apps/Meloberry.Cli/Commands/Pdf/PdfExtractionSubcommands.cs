using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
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

            var ingestRes = await ingestPdfHandler.HandleAsync(
                new IngestPdfWithCacheCommand(
                    PdfPath: fullPdf,
                    WorkspaceDirectory: workspace,
                    ConfidenceOverride: confidence,
                    Refresh: context.HasFlag("refresh"),
                    Offline: context.HasFlag("offline")),
                context.CancellationToken);
            if (!ingestRes.IsSuccess)
                return ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var warnings = await CollectRuntimeWarningsAsync(context);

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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--emit-boxes-json|--emit-boxes-yaml] [--for relabel|diagram-explore]", context.GlobalOptions.Json);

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

            var explicitFor = context.GetOptionValue("for");
            var targetSpec = (explicitFor ?? "relabel").Trim().ToLowerInvariant();
            if (targetSpec is not ("relabel" or "diagram-explore"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --for '{targetSpec}'. Use 'relabel' or 'diagram-explore'.", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            bool emitBoxesYaml = context.HasFlag("emit-boxes-yaml");
            bool emitBoxesJson = context.HasFlag("emit-boxes-json");
            bool obfuscateLabels = context.HasFlag("obfuscate-labels");
            if (emitBoxesYaml && emitBoxesJson)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Options '--emit-boxes-json' and '--emit-boxes-yaml' are mutually exclusive. Choose one format.",
                    context.GlobalOptions.Json);

            if (obfuscateLabels && (emitBoxesJson || emitBoxesYaml || !string.IsNullOrWhiteSpace(explicitFor)))
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Option '--obfuscate-labels' cannot be combined with '--emit-boxes-json', '--emit-boxes-yaml', or '--for {targetSpec}'. Interactive '{targetSpec}' slides require an unmasked image with client-side occlusion boxes.",
                    context.GlobalOptions.Json);

            bool detectLabelsOnly = (emitBoxesYaml || emitBoxesJson) && !obfuscateLabels;

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr))
                return dpiErr!.Value;
            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "mask-padding", 0, 20, out int? maskPaddingPx, out var maskPadErr))
                return maskPadErr!.Value;
            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "padding", 0, 100, out int? paddingPx, out var padErr))
                return padErr!.Value;

            var tableFormat = context.GetOptionValue("table-format");
            if (!string.IsNullOrWhiteSpace(tableFormat) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("image", StringComparison.Ordinal) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("markdown", StringComparison.Ordinal) &&
                !tableFormat.Trim().ToLowerInvariant().Equals("both", StringComparison.Ordinal))
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --table-format '{tableFormat}'. Use 'image', 'markdown', or 'both'.", context.GlobalOptions.Json);
            }

            var obfuscateStyle = context.GetOptionValue("style") ?? context.GetOptionValue("mask-style");
            var obfuscateColorHex = context.GetOptionValue("color") ?? context.GetOptionValue("mask-color");

            var extractRes = await extractFiguresHandler.HandleAsync(
                new ExtractPdfFiguresCommand(
                    WorkspaceDirectory: workspace,
                    PdfPath: resolvedTarget,
                    Selectors: selectors,
                    OutputSubdirectory: outSubdir,
                    Format: format,
                    IncludeCaption: context.HasFlag("include-caption"),
                    ObfuscateAllLabels: obfuscateLabels,
                    ConfidenceThreshold: confidence,
                    Dpi: dpi,
                    PaddingPx: paddingPx,
                    IgnoreSavedMasks: context.HasFlag("ignore-saved-masks"),
                    ObfuscateStyle: obfuscateStyle,
                    ObfuscateColorHex: obfuscateColorHex,
                    IncludeMetadata: detectLabelsOnly || obfuscateLabels,
                    RetainDatabase: true,
                    Offline: context.HasFlag("offline"),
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

            var warnings = await CollectRuntimeWarningsAsync(context);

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
                        boxesYaml,
                        rawBoxesYamlForText = boxesYaml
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
                    .Where(a => !string.IsNullOrWhiteSpace(a.rawBoxesYamlForText))
                    .Select(a => $"# {a.ImagePath}\n{a.rawBoxesYamlForText}");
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

            var jsonArtifacts = artifacts.Select(a => new
            {
                a.FigureId,
                a.PageNumber,
                a.ImagePath,
                a.MasksPath,
                a.Category,
                a.OutputMarkdownPath,
                a.CoordsJsonPath,
                a.VectorSvgPath,
                a.ParentFigureId,
                a.PanelLabel,
                a.PixelWidth,
                a.PixelHeight,
                a.caption,
                a.label,
                a.FigureNumber,
                a.maskCount,
                a.masks,
                a.needsReview,
                a.boxes,
                a.boxesYaml
            }).ToList();

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    workspacePath = extracted.WorkspaceDirectory,
                    extractedCount = artifacts.Count,
                    imagePaths = artifacts.Select(a => a.ImagePath).ToList()
                }
                : new
                {
                    workspacePath = extracted.WorkspaceDirectory,
                    extractedCount = artifacts.Count,
                    changedAssets = verbose ? extracted.ChangedRelativePaths : null,
                    artifacts = jsonArtifacts,
                    warnings = warnings.Count > 0 ? warnings : null
                };

            CliCommandHelpers.WriteOutput(context, payload, textSummary);
            return ExitCodes.Success;
        }

        private async Task<int> HandleTextAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf text <pdfPath|docId> [--pages 1-5|all] [--format markdown|json] [--headings-only] [--include-captions] [-o file]", context.GlobalOptions.Json);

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

            var pdfFormat = headingsOnly ? "json" : requestedFormat;
            var headingQuery = context.GetOptionValue("heading");
            var res = await pdfExtraction.ExtractTextAsync(resolvedTarget, pages, pdfFormat, includeCaptions, headingQuery: headingQuery, ct: context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var warnings = await CollectRuntimeWarningsAsync(context);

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
                    var writeRes = await WriteTextOutputFileAsync(
                        outFile,
                        string.Equals(rawFormat, "json", StringComparison.OrdinalIgnoreCase)
                            ? JsonSerializer.Serialize(headingItems, MeloberryJsonOptions.IndentedCamelCase) + "\n"
                            : tocMd + "\n",
                        context.CancellationToken);
                    if (!writeRes.IsSuccess)
                        return writeRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                    writtenPath = writeRes.Value;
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
                var writeRes = await WriteTextOutputFileAsync(outFile, fileBody, context.CancellationToken);
                if (!writeRes.IsSuccess)
                    return writeRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                var writtenPath = writeRes.Value;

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
                    "Usage: mby pdf unpack <pdfPath> [--workspace dir] [--pattern sections|pages|single] [--pages 1-5|all] [--no-figures] [--obfuscate-labels] [--include-captions] [--out-subdir dir] [--assets-subdir dir] [--format png|jpg] [--confidence 0..1]",
                    context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? confidence, out int? confErr))
                return confErr!.Value;

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "split-level", 1, 4, 2, out int splitLevel, out var slErr))
                return slErr!.Value;
            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "folder-threshold", 1, 4, 2, out int folderThreshold, out var ftErr))
                return ftErr!.Value;
            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "mask-padding", 0, 20, out int? maskPaddingPx, out var mpErr))
                return mpErr!.Value;

            Action<PdfProgressDto>? onProgress = null;
            if (!context.GlobalOptions.Quiet && !context.GlobalOptions.Json)
            {
                string lastLine = string.Empty;
                int lastPercent = -1;
                long lastTickMs = 0;
                onProgress = p =>
                {
                    var nowMs = Environment.TickCount64;
                    int pct = p.Percent ?? lastPercent;
                    bool significant = pct == 100 || pct != lastPercent || nowMs - lastTickMs >= 400;
                    if (!significant) return;
                    var line = pct >= 0
                        ? $"[pdf unpack] {pct,3}% {p.Message}"
                        : $"[pdf unpack] {p.Message}";
                    if (string.Equals(line, lastLine, StringComparison.Ordinal)) return;
                    lastLine = line;
                    lastPercent = pct;
                    lastTickMs = nowMs;
                    context.Console.Error.WriteLine(line);
                };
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
                SplitLevel: splitLevel,
                FolderThreshold: folderThreshold,
                HeadingQuery: context.GetOptionValue("heading"),
                AssetLayout: context.GetOptionValue("asset-layout") ?? "assigned",
                TableFormat: context.GetOptionValue("table-format") ?? "both",
                EmitCoords: context.HasFlag("coords"),
                TightLabelMasks: context.HasFlag("tight-label-masks"),
                MaskPaddingPx: maskPaddingPx,
                SplitPanels: context.HasFlag("split-panels"),
                PreserveVectors: context.HasFlag("preserve-vectors"),
                Offline: context.HasFlag("offline"),
                OnProgress: onProgress);

            var unpackRes = await unpackPdfHandler.HandleAsync(command, context.CancellationToken);
            if (!unpackRes.IsSuccess)
                return unpackRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var runtimeWarnings = await CollectRuntimeWarningsAsync(context);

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
                    warnings = allWarnings.Count > 0 ? allWarnings : null
                }
                : v with { Warnings = allWarnings.Count > 0 ? allWarnings : null };

            CliCommandHelpers.WriteOutput(context, jsonPayload, FormatUnpackSummary(v));
            return ExitCodes.Success;
        }

        private async Task<int> HandleRenderAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf render <pdfPath|docId> [--pages 1-3|all] [--dpi 150] [--format png|jpg] [--overlay] [-o dir]", context.GlobalOptions.Json);

            var (docId, resolveErr) = await ResolveOrIngestDocumentIdAsync(context, context.PositionalArgs[1].Trim());
            if (resolveErr is not null) return resolveErr.Value;

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr))
                return dpiErr!.Value;

            var format = (context.GetOptionValue("format") ?? "png").Trim().ToLowerInvariant();
            var outDir = context.GetOptionValue("out");
            bool overlay = context.HasFlag("overlay");
            var rawPages = context.GetOptionValue("pages");

            if (string.IsNullOrWhiteSpace(rawPages) || rawPages.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var res = await renderPagesHandler.HandleAsync(
                    new RenderPagesCommand(docId!, PageNumber: null, RenderAll: true, OutputDirectory: outDir, Format: format, Dpi: dpi, Overlay: overlay),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                CliCommandHelpers.WriteOutput(context, res.Value, $"Rendered {res.Value.RenderedCount} page(s) of '{docId}' into '{res.Value.OutputDirectory}'.");
                return ExitCodes.Success;
            }

            var pageNumbers = ParsePageRange(rawPages);
            if (pageNumbers.Count == 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --pages range '{rawPages}'. Use e.g. '1', '1-3', '2,4-6', or 'all'.", context.GlobalOptions.Json);

            var allArtifacts = new List<RenderedPageArtifact>();
            RenderPagesResponse? lastResp = null;
            foreach (var p in pageNumbers)
            {
                var res = await renderPagesHandler.HandleAsync(
                    new RenderPagesCommand(docId!, PageNumber: p, RenderAll: false, OutputDirectory: outDir, Format: format, Dpi: dpi, Overlay: overlay),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                lastResp = res.Value;
                allArtifacts.AddRange(res.Value.Artifacts);
            }

            var combined = lastResp! with { RenderedCount = allArtifacts.Count, Artifacts = allArtifacts };
            CliCommandHelpers.WriteOutput(context, combined, $"Rendered {combined.RenderedCount} page(s) of '{docId}' into '{combined.OutputDirectory}'.");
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
    }
}
