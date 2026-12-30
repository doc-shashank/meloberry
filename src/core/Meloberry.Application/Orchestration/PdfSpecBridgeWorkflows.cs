using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;

namespace Meloberry.Application.Orchestration;

/// <summary>
/// Spec-aware PDF extraction preset bridging <c>Pdf</c> extraction options with Meloberry <c>ContentSpecs</c> topics.
/// Lives in <c>Orchestration</c> so the <c>Pdf</c> vertical domain stays strictly decoupled from study spec names.
/// </summary>
public sealed record SpecExtractionPreset(
    string SpecTopic,
    string DisplayName,
    string Summary,
    bool ObfuscateLabels,
    bool DetectLabelsMetadataOnly,
    bool EmitCoords,
    bool IncludeCaptionInBitmap,
    TableOutputFormat TableFormat,
    bool SplitPanels,
    bool PreserveVectors,
    string PreferredTargetField)
{
    public static readonly IReadOnlyList<string> CanonicalPresetKeys =
        ["relabel", "diagram-explore", "table", "equation", "image", "default"];

    public static IReadOnlyDictionary<string, SpecExtractionPreset> GetCanonicalCatalog()
    {
        var map = new Dictionary<string, SpecExtractionPreset>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in CanonicalPresetKeys)
            map[key] = ForSpecTopic(string.Equals(key, "default", StringComparison.Ordinal) ? null : key);
        return map;
    }

    public static SpecExtractionPreset ForSpecTopic(string? specTopic)
    {
        var normalized = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "relabel" or "question-relabel" => new SpecExtractionPreset(
                SpecTopic: "relabel",
                DisplayName: "Relabel",
                Summary: "Extracts an unmasked diagram image alongside normalized [0..1] label occlusion boxes for interactive relabeling.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: true,
                EmitCoords: true,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "boxes"),

            "diagram-explore" or "diagram_explore" => new SpecExtractionPreset(
                SpecTopic: "diagram-explore",
                DisplayName: "Diagram Explore",
                Summary: "Keeps diagram labels crisp and pre-loads normalized [0..1] hotspot regions for interactive exploration.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: true,
                EmitCoords: true,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "hotspots"),

            "table" => new SpecExtractionPreset(
                SpecTopic: "table",
                DisplayName: "Table",
                Summary: "Extracts structured GFM Markdown headers & rows alongside a reference bitmap crop.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Both,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "table"),

            "equation" or "formula" => new SpecExtractionPreset(
                SpecTopic: "text",
                DisplayName: "Equation (KaTeX)",
                Summary: "Extracts KaTeX-ready LaTeX math block with optional high-DPI image fallback.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "text"),

            "image" => new SpecExtractionPreset(
                SpecTopic: "image",
                DisplayName: "Image",
                Summary: "Extracts clean figure bitmap without baked caption and populates structured caption & alt metadata.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "image"),

            _ => new SpecExtractionPreset(
                SpecTopic: string.IsNullOrWhiteSpace(normalized) ? "question-image" : normalized,
                DisplayName: string.IsNullOrWhiteSpace(normalized) ? "Question Image" : normalized,
                Summary: "Attaches a crisp unmasked figure bitmap to imagePath while preserving existing question text and options.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "imagePath")
        };
    }

    public static bool IsTableTarget(string? specTopic) =>
        string.Equals((specTopic ?? string.Empty).Trim(), "table", StringComparison.OrdinalIgnoreCase);

    public static bool PrefersLabelCoords(string? specTopic)
    {
        var t = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        return t is "relabel" or "question-relabel" or "diagram-explore" or "diagram_explore";
    }
}

public sealed record ApplyPdfToSpecCommand(
    string Target,
    string WorkspaceDirectory,
    string SpecTopic = "image",
    string? ComponentId = null,
    string? SpecId = null,
    IReadOnlyList<string>? Selectors = null,
    string? OutputDirectory = null,
    string? OutputSubdirectory = "assets",
    string Format = "png",
    int? Dpi = null,
    int? PaddingPx = null,
    bool? IncludeCaption = null,
    bool? ObfuscateLabels = null,
    bool? EmitCoords = null,
    string? TableFormat = null,
    string? MaskStyle = null,
    string? MaskColorHex = null,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    bool? UseSavedMasksOnly = null,
    IReadOnlyDictionary<int, string>? LabelOverrides = null,
    JsonElement? ExistingData = null,
    string? EquationLatex = null,
    bool PreferEquationImage = false,
    string? SourcePdfPath = null,
    string? SourceDocumentTitle = null,
    string Source = "gui");

public sealed record ApplyPdfToSpecResponse(
    SpecExtractionPreset Preset,
    string SpecTopic,
    string? ComponentId,
    string? SpecId,
    string ImagePath,
    string? RawImagePath,
    JsonElement SpecData,
    object? Draft,
    ExtractedPdfFigureArtifact Artifact,
    bool AppliedToDraft = false);

public sealed class ApplyPdfToSpecHandler(
    GetTargetHandler getTargetHandler,
    ExtractPdfFiguresHandler extractFiguresHandler,
    GetSessionEditorHandler getSessionEditorHandler,
    MutateSessionAuthoringHandler mutateSessionHandler,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<ApplyPdfToSpecResponse>> HandleAsync(
        ApplyPdfToSpecCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return new Error("Pdf.MissingTarget", "A figureId or target is required.", ErrorType.Validation);

        var workspaceDir = string.IsNullOrWhiteSpace(command.WorkspaceDirectory)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : command.WorkspaceDirectory;

        bool hasComp = !string.IsNullOrWhiteSpace(command.ComponentId);
        bool hasSpec = !string.IsNullOrWhiteSpace(command.SpecId);
        if (hasComp != hasSpec)
            return new Error("Cli.InvalidArgs", "Provide both '--comp <compId>' and '--spec <specId>' together to mutate a draft spec, or omit both to preview/extract without modifying a draft.", ErrorType.Validation);

        var specTopic = (command.SpecTopic ?? "image").Trim().ToLowerInvariant();
        if (specTopic is "equation" or "formula")
        {
            return new Error(
                "Pdf.InvalidTopic",
                $"Topic '{command.SpecTopic}' is not a Meloberry ContentSpec topic.",
                ErrorType.Validation,
                Hint: "Use '--topic text --latex \"...\"' for KaTeX math blocks or '--topic image' for equation image fallbacks.");
        }

        if (!IsSupportedApplySpecTopic(specTopic))
        {
            return new Error(
                "Pdf.InvalidTopic",
                $"Unsupported --topic '{command.SpecTopic}'. Allowed topics: image, relabel, diagram-explore, table, text, mcq, flashcard, spot-error, numeric.",
                ErrorType.Validation);
        }

        var preset = SpecExtractionPreset.ForSpecTopic(specTopic);

        if (command.ObfuscateLabels == true && specTopic is "relabel" or "question-relabel" or "diagram-explore" or "diagram_explore")
        {
            return new Error(
                "Cli.InvalidArgs",
                $"Option '--obfuscate-labels' cannot be used with '--topic {specTopic}'. Interactive '{specTopic}' specs require an unmasked PNG with client-side occlusion boxes.",
                ErrorType.Validation);
        }

        bool obfuscateLabels = command.ObfuscateLabels ?? preset.ObfuscateLabels;
        bool emitCoords = command.EmitCoords ?? preset.EmitCoords;
        bool includeCaption = command.IncludeCaption ?? preset.IncludeCaptionInBitmap;
        bool detectLabelsOnly = !obfuscateLabels && (emitCoords || preset.DetectLabelsMetadataOnly);
        string tableFormat = command.TableFormat ?? ExtractionOptions.FormatTableFormat(preset.TableFormat);

        bool useSavedMasksOnly = command.UseSavedMasksOnly ?? false;
        FigureDetailResponse? figureDetail = null;
        string? docTitle = command.SourceDocumentTitle;
        string? docPdfPath = command.SourcePdfPath;
        string? docId = null;

        var detailRes = await getTargetHandler.HandleAsync(new GetTargetQuery(command.Target.Trim(), ViewMode.Full), cancellationToken);
        if (detailRes.IsSuccess)
        {
            figureDetail = detailRes.Value.Figure;
            docId = detailRes.Value.DocumentId;
            docTitle ??= detailRes.Value.Title;
            if (string.IsNullOrWhiteSpace(docTitle) && !string.IsNullOrWhiteSpace(docId))
            {
                var docOutlineRes = await getTargetHandler.HandleAsync(new GetTargetQuery(docId, ViewMode.Outline), cancellationToken);
                if (docOutlineRes.IsSuccess)
                    docTitle = docOutlineRes.Value.Title;
            }
            if (!command.UseSavedMasksOnly.HasValue && figureDetail?.LabelMasks is { Count: > 0 })
                useSavedMasksOnly = true;
        }

        string? explicitOutDir = command.OutputDirectory;
        string? outputSubdir = string.IsNullOrWhiteSpace(explicitOutDir) ? (command.OutputSubdirectory ?? "assets") : null;

        var extractRes = await extractFiguresHandler.HandleAsync(
            new ExtractPdfFiguresCommand(
                WorkspaceDirectory: workspaceDir,
                PdfPath: command.Target.Trim(),
                Selectors: command.Selectors,
                OutputSubdirectory: outputSubdir,
                Format: command.Format,
                IncludeCaption: includeCaption,
                ObfuscateAllLabels: obfuscateLabels,
                ExplicitOutputDirectory: explicitOutDir,
                Dpi: command.Dpi,
                PaddingPx: command.PaddingPx,
                ObfuscateStyle: command.MaskStyle,
                ObfuscateColorHex: command.MaskColorHex,
                IncludeMetadata: emitCoords || obfuscateLabels || detectLabelsOnly,
                RetainDatabase: true,
                DetectLabelsMetadataOnly: detectLabelsOnly,
                TableFormat: tableFormat,
                EmitCoords: emitCoords,
                TightLabelMasks: command.TightLabelMasks,
                MaskPaddingPx: command.MaskPaddingPx,
                SplitPanels: command.SplitPanels,
                PreserveVectors: command.PreserveVectors,
                UseSavedMasksOnly: useSavedMasksOnly),
            cancellationToken);
        if (!extractRes.IsSuccess) return extractRes.Error!;

        var artifact = extractRes.Value.Figures.FirstOrDefault();
        var rawArtifact = extractRes.Value.RawFigures?.FirstOrDefault();
        if (artifact is null || rawArtifact is null)
            return new Error("Pdf.ExtractEmpty", "No figure was extracted from the PDF.", ErrorType.Failure);

        JsonObject dataObj = new();
        if (command.ExistingData is { ValueKind: JsonValueKind.Object } existingEl)
        {
            dataObj = JsonNode.Parse(existingEl.GetRawText()) as JsonObject ?? new JsonObject();
        }
        else if (!string.IsNullOrWhiteSpace(command.ComponentId) && !string.IsNullOrWhiteSpace(command.SpecId))
        {
            var curSessionRes = await getSessionEditorHandler.HandleAsync(new GetSessionEditorQuery(WorkspacePath: workspaceDir), cancellationToken);
            var existingSpec = curSessionRes.IsSuccess
                ? (curSessionRes.Value.Session.Components ?? [])
                    .FirstOrDefault(c => string.Equals(c.Id, command.ComponentId, StringComparison.Ordinal))
                    ?.OrderedItems?.FirstOrDefault(s => string.Equals(s.Id, command.SpecId, StringComparison.Ordinal))
                : null;
            if (existingSpec?.Content?.Data is { ValueKind: JsonValueKind.Object } savedData)
                dataObj = JsonNode.Parse(savedData.GetRawText()) as JsonObject ?? new JsonObject();
        }

        string relImagePath = artifact.ImagePath ?? string.Empty;
        var (cleanCaption, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(artifact.Caption);
        var (cleanLabel, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(artifact.Label);

        var mappingRes = ApplyPresetDataMapping(
            specTopic,
            dataObj,
            relImagePath,
            cleanCaption,
            cleanLabel,
            artifact.Masks,
            rawArtifact.OutputMarkdownPath,
            command.LabelOverrides,
            command.EquationLatex,
            command.PreferEquationImage);
        if (!mappingRes.IsSuccess) return mappingRes.Error!;

        // Attach page citation metadata cleanly in spec data so cards preserve PDF back-links
        if (artifact.PageNumber > 0)
        {
            var citationObj = new JsonObject
            {
                ["pageNumber"] = artifact.PageNumber,
                ["figureId"] = artifact.FigureId
            };
            if (!string.IsNullOrWhiteSpace(docId)) citationObj["documentId"] = docId;
            if (!string.IsNullOrWhiteSpace(docTitle)) citationObj["sourceTitle"] = docTitle;
            if (!string.IsNullOrWhiteSpace(docPdfPath)) citationObj["sourcePath"] = docPdfPath;
            if (figureDetail is not null)
            {
                citationObj["region"] = new JsonArray(
                    Math.Round(figureDetail.BoundingBoxPts.X, 2),
                    Math.Round(figureDetail.BoundingBoxPts.Y, 2),
                    Math.Round(figureDetail.BoundingBoxPts.Width, 2),
                    Math.Round(figureDetail.BoundingBoxPts.Height, 2));
            }
            dataObj["sourceCitation"] = citationObj;
        }

        using var docJson = JsonDocument.Parse(dataObj.ToJsonString());
        JsonElement shapedData = docJson.RootElement.Clone();

        object? mutatedSession = null;
        if (!string.IsNullOrWhiteSpace(command.ComponentId) && !string.IsNullOrWhiteSpace(command.SpecId))
        {
            var mutRes = await mutateSessionHandler.HandleAsync(
                new MutateSessionAuthoringCommand(
                    Mutation: new SessionMutation.SetSpecContent(
                        ComponentId: command.ComponentId.Trim(),
                        SpecId: command.SpecId.Trim(),
                        ContentMode: SpecContentMode.Data,
                        Data: shapedData,
                        BodyFile: null),
                    WorkspacePath: workspaceDir),
                cancellationToken);
            if (!mutRes.IsSuccess) return mutRes.Error!;
            mutatedSession = mutRes.Value.Session;
        }

        return Result<ApplyPdfToSpecResponse>.Success(new ApplyPdfToSpecResponse(
            Preset: preset,
            SpecTopic: specTopic,
            ComponentId: command.ComponentId,
            SpecId: command.SpecId,
            ImagePath: relImagePath,
            RawImagePath: rawArtifact.ImagePath,
            SpecData: shapedData,
            Draft: mutatedSession,
            Artifact: artifact,
            AppliedToDraft: mutatedSession is not null));
    }

    private static bool IsSupportedApplySpecTopic(string normalizedTopic) =>
        normalizedTopic is
            "image" or "relabel" or "question-relabel" or
            "diagram-explore" or "diagram_explore" or
            "table" or "text" or
            "mcq" or "flashcard" or "spot-error" or "numeric";

    public static Result ApplyPresetDataMapping(
        string specTopic,
        JsonObject dataObj,
        string relImagePath,
        string? cleanCaption,
        string? cleanLabel,
        IReadOnlyList<NormalizedMaskBoxDto>? masks,
        string? outputMarkdownPath,
        IReadOnlyDictionary<int, string>? customLabels = null,
        string? equationLatex = null,
        bool preferEquationImage = false)
    {
        var normalizedTopic = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedTopic is "text" or "equation" or "formula")
        {
            if (!preferEquationImage && !string.IsNullOrWhiteSpace(equationLatex))
            {
                var trimmed = equationLatex.Trim();
                var mathBlock = trimmed.StartsWith("$$", StringComparison.Ordinal)
                    ? trimmed
                    : "$$\n" + trimmed + "\n$$";
                var heading = !string.IsNullOrWhiteSpace(cleanCaption) ? cleanCaption : cleanLabel;
                dataObj["text"] = !string.IsNullOrWhiteSpace(heading)
                    ? $"**{heading}**\n\n{mathBlock}"
                    : mathBlock;
                return Result.Success();
            }

            if (normalizedTopic == "text")
            {
                var fallbackCaption = cleanCaption ?? cleanLabel ?? "Figure";
                dataObj["text"] = $"![{fallbackCaption}]({relImagePath})";
                return Result.Success();
            }

            // Image fallback for complex/scanned equations
            dataObj["imagePath"] = relImagePath;
            if (!string.IsNullOrWhiteSpace(cleanCaption))
                dataObj["caption"] = cleanCaption;
            dataObj["alt"] = cleanCaption ?? cleanLabel ?? "Equation figure";
            return Result.Success();
        }

        if (normalizedTopic == "table")
        {
            if (!string.IsNullOrWhiteSpace(outputMarkdownPath) && File.Exists(outputMarkdownPath))
            {
                var md = File.ReadAllText(outputMarkdownPath);
                if (TryParseGfmTable(md, out var headers, out var rows))
                {
                    if (!string.IsNullOrWhiteSpace(cleanCaption) || !string.IsNullOrWhiteSpace(cleanLabel))
                        dataObj["title"] = cleanCaption ?? cleanLabel;

                    var hdrArr = new JsonArray();
                    foreach (var h in headers) hdrArr.Add(h);
                    dataObj["headers"] = hdrArr;

                    var rowArr = new JsonArray();
                    foreach (var r in rows)
                    {
                        var cells = new JsonArray();
                        foreach (var cell in r) cells.Add(cell);
                        rowArr.Add(cells);
                    }
                    dataObj["rows"] = rowArr;
                    return Result.Success();
                }
            }

            return new Error(
                "Pdf.TableParseFailed",
                "Could not parse a GFM table from the extracted PDF region. Try adjusting the crop bounds or applying as an image instead.",
                ErrorType.Validation);
        }

        if (normalizedTopic == "flashcard")
        {
            dataObj.Remove("imagePath");
            if (dataObj["front"] is not JsonObject frontObj)
            {
                frontObj = new JsonObject();
                dataObj["front"] = frontObj;
            }
            frontObj["imagePath"] = relImagePath;
            if (frontObj["position"] is null)
                frontObj["position"] = "belowImage";

            if (dataObj["back"] is not JsonObject backObj)
            {
                backObj = new JsonObject { ["text"] = cleanCaption ?? cleanLabel ?? string.Empty };
                dataObj["back"] = backObj;
            }
            return Result.Success();
        }

        dataObj["imagePath"] = relImagePath;

        if (normalizedTopic == "image")
        {
            if (!string.IsNullOrWhiteSpace(cleanCaption))
                dataObj["caption"] = cleanCaption;
            if (string.IsNullOrWhiteSpace(dataObj["alt"]?.GetValue<string>()))
                dataObj["alt"] = cleanCaption ?? cleanLabel ?? "Extracted PDF figure";
            return Result.Success();
        }

        if (normalizedTopic is "relabel" or "question-relabel")
        {
            if (masks is { Count: > 0 })
            {
                var boxArr = new JsonArray();
                for (int i = 0; i < masks.Count; i++)
                {
                    var m = masks[i];
                    var rawLbl = customLabels is not null && customLabels.TryGetValue(m.Index, out var ov) && !string.IsNullOrWhiteSpace(ov)
                        ? ov.Trim()
                        : (PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).Text ?? $"Label {i + 1}");

                    var boxObj = new JsonObject
                    {
                        ["label"] = rawLbl,
                        ["rect"] = new JsonArray(Math.Round(m.X, 4), Math.Round(m.Y, 4), Math.Round(m.Width, 4), Math.Round(m.Height, 4))
                    };
                    boxArr.Add(boxObj);
                }
                dataObj.Remove("masksPath");
                dataObj.Remove("include");
                dataObj["boxes"] = boxArr;
            }
            if (string.IsNullOrWhiteSpace(dataObj["prompt"]?.GetValue<string>()))
                dataObj["prompt"] = !string.IsNullOrWhiteSpace(cleanCaption)
                    ? $"Label the structures shown in {cleanCaption}."
                    : "Label the highlighted structures in the diagram.";
            return Result.Success();
        }

        if (normalizedTopic is "diagram-explore" or "diagram_explore")
        {
            if (masks is { Count: > 0 })
            {
                var hsArr = new JsonArray();
                for (int i = 0; i < masks.Count; i++)
                {
                    var m = masks[i];
                    var rawLbl = customLabels is not null && customLabels.TryGetValue(m.Index, out var ov) && !string.IsNullOrWhiteSpace(ov)
                        ? ov.Trim()
                        : (PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).Text ?? $"Region {i + 1}");

                    hsArr.Add(new JsonObject
                    {
                        ["label"] = rawLbl,
                        ["rect"] = new JsonArray(Math.Round(m.X, 4), Math.Round(m.Y, 4), Math.Round(m.Width, 4), Math.Round(m.Height, 4)),
                        ["note"] = $"Explain the role of {rawLbl}."
                    });
                }
                dataObj.Remove("masksPath");
                dataObj["hotspots"] = hsArr;
            }
            if (string.IsNullOrWhiteSpace(dataObj["title"]?.GetValue<string>()) &&
                (!string.IsNullOrWhiteSpace(cleanCaption) || !string.IsNullOrWhiteSpace(cleanLabel)))
            {
                dataObj["title"] = cleanCaption ?? cleanLabel;
            }
        }

        return Result.Success();
    }

    public static bool TryParseGfmTable(string markdown, out List<string> headers, out List<List<string>> rows)
    {
        headers = [];
        rows = [];
        if (string.IsNullOrWhiteSpace(markdown))
            return false;

        var lines = markdown
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains('|'))
            .ToList();
        if (lines.Count < 2)
            return false;

        static List<string> SplitCells(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
            if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
            return trimmed.Split('|').Select(c => c.Trim()).ToList();
        }

        static bool IsSeparatorLine(string line)
        {
            var cells = SplitCells(line);
            return cells.Count > 0 && cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':' or ' '));
        }

        int sepIdx = -1;
        for (int i = 1; i < lines.Count; i++)
        {
            if (IsSeparatorLine(lines[i]))
            {
                sepIdx = i;
                break;
            }
        }
        if (sepIdx < 1)
            return false;

        headers = SplitCells(lines[sepIdx - 1]);
        if (headers.Count == 0)
            return false;

        for (int i = sepIdx + 1; i < lines.Count; i++)
        {
            if (IsSeparatorLine(lines[i])) continue;
            var cells = SplitCells(lines[i]);
            while (cells.Count < headers.Count) cells.Add(string.Empty);
            if (cells.Count > headers.Count) cells = cells.Take(headers.Count).ToList();
            rows.Add(cells);
        }

        return headers.Count > 0;
    }
}

public sealed record BatchPdfQueueItem(
    string FigureId,
    string SpecTopic,
    string? TargetComponentId = null,
    string? EquationLatex = null,
    bool PreferEquationImage = false,
    IReadOnlyDictionary<int, string>? LabelOverrides = null);

public sealed record BatchApplyPdfItemsCommand(
    string WorkspaceDirectory,
    IReadOnlyList<BatchPdfQueueItem> Items,
    string? DefaultArticleComponentId = null,
    string? DefaultQuizComponentId = null,
    string Format = "png",
    int? Dpi = null,
    string Source = "gui",
    string? OutputSubdirectory = null,
    bool? ObfuscateLabels = null,
    bool? EmitCoords = null,
    bool? IncludeCaption = null,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    string? MaskStyle = null,
    string? MaskColorHex = null,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    string? TableFormat = null);

public sealed record BatchAppliedPdfItemResult(
    string FigureId,
    string SpecTopic,
    string ComponentId,
    string SpecId,
    string ImagePath);

public sealed record BatchApplyPdfItemsResponse(
    int AddedCount,
    IReadOnlyList<BatchAppliedPdfItemResult> Applied,
    object? Draft);

/// <summary>
/// Atomically extracts and appends multiple queued PDF figures, tables, and equations
/// into the active workspace draft inside a single <see cref="IChainTransactionManager"/> scope.
/// </summary>
public sealed class BatchApplyPdfItemsHandler(
    ApplyPdfToSpecHandler applyPdfToSpecHandler,
    ExtractEquationLatexHandler extractEquationLatexHandler,
    GetSessionEditorHandler getSessionEditorHandler,
    MutateSessionAuthoringHandler mutateSessionHandler,
    IChainTransactionManager transactionManager,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    private static readonly HashSet<string> QuizTopics = new(
        ContentTopicCatalog.QuizTopics.Append("question-relabel"),
        StringComparer.OrdinalIgnoreCase);

    public async Task<Result<BatchApplyPdfItemsResponse>> HandleAsync(
        BatchApplyPdfItemsCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Items is null || command.Items.Count == 0)
            return new Error("Pdf.BatchEmpty", "No PDF items were queued for batch import.", ErrorType.Validation);

        var workspaceDir = string.IsNullOrWhiteSpace(command.WorkspaceDirectory)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : command.WorkspaceDirectory;

        using var tx = transactionManager.Begin();
        transactionManager.NotifyWorkspaceMutating(workspaceDir);

        var sessionRes = await getSessionEditorHandler.HandleAsync(new GetSessionEditorQuery(WorkspacePath: workspaceDir), cancellationToken);
        if (!sessionRes.IsSuccess) return sessionRes.Error!;

        var snapshot = sessionRes.Value.Session;
        string? articleCompId = command.DefaultArticleComponentId
            ?? (snapshot.Components ?? []).FirstOrDefault(c => c.Kind == ComponentKind.Article)?.Id;
        string? quizCompId = command.DefaultQuizComponentId
            ?? (snapshot.Components ?? []).FirstOrDefault(c => c.Kind == ComponentKind.Quiz)?.Id;

        var applied = new List<BatchAppliedPdfItemResult>();
        object? latestSession = snapshot;
        var effectiveOutSubdir = string.IsNullOrWhiteSpace(command.OutputSubdirectory)
            ? "assets"
            : command.OutputSubdirectory.Trim();
        if (!PathConfinement.TryResolveInside(workspaceDir, effectiveOutSubdir, out _))
            return new Error("Pdf.InvalidOutputPath", $"Output subdirectory '{effectiveOutSubdir}' must stay inside the active workspace.", ErrorType.Validation);

        for (int i = 0; i < command.Items.Count; i++)
        {
            var item = command.Items[i];
            if (item is null)
                return new Error("Json.ParseError", $"Batch PDF item at index {i} cannot be null.", ErrorType.Validation);

            var rawTopic = (item.SpecTopic ?? "image").Trim().ToLowerInvariant();
            bool isQuiz = QuizTopics.Contains(rawTopic);
            string? resolvedLatex = item.EquationLatex;
            bool preferEqImage = item.PreferEquationImage;

            if (rawTopic is "equation" or "formula" && !preferEqImage && string.IsNullOrWhiteSpace(resolvedLatex))
            {
                var eqRes = await extractEquationLatexHandler.HandleAsync(
                    new ExtractEquationLatexCommand(item.FigureId), cancellationToken);
                if (eqRes.IsSuccess && !string.IsNullOrWhiteSpace(eqRes.Value.Latex) && !eqRes.Value.RecommendImageFallback)
                    resolvedLatex = eqRes.Value.Latex;
                else
                    preferEqImage = true;
            }

            string canonicalTopic = rawTopic switch
            {
                "question-relabel" => "relabel",
                "diagram_explore" => "diagram-explore",
                "equation" or "formula" => preferEqImage || string.IsNullOrWhiteSpace(resolvedLatex) ? "image" : "text",
                _ => rawTopic
            };

            string? targetCompId = item.TargetComponentId ?? (isQuiz ? quizCompId : articleCompId);
            if (string.IsNullOrWhiteSpace(targetCompId))
            {
                var addCompRes = await mutateSessionHandler.HandleAsync(
                    new MutateSessionAuthoringCommand(
                        Mutation: new SessionMutation.AddComponent(
                            Kind: isQuiz ? ComponentKind.Quiz : ComponentKind.Article,
                            Title: isQuiz ? "PDF Review Questions" : "PDF Study Notes"),
                        WorkspacePath: workspaceDir),
                    cancellationToken);
                if (!addCompRes.IsSuccess) return addCompRes.Error!;
                targetCompId = addCompRes.Value.TargetComponentId;
                if (isQuiz) quizCompId = targetCompId; else articleCompId = targetCompId;
            }

            var addSpecRes = await mutateSessionHandler.HandleAsync(
                new MutateSessionAuthoringCommand(
                    Mutation: new SessionMutation.AddSpec(
                        ComponentId: targetCompId!,
                        Topic: canonicalTopic),
                    WorkspacePath: workspaceDir),
                cancellationToken);
            if (!addSpecRes.IsSuccess) return addSpecRes.Error!;
            string specId = addSpecRes.Value.TargetSpecId!;

            bool isInteractiveOverlayTopic = canonicalTopic is "relabel" or "question-relabel" or "diagram-explore" or "diagram_explore";
            var applyRes = await applyPdfToSpecHandler.HandleAsync(
                new ApplyPdfToSpecCommand(
                    Target: item.FigureId,
                    WorkspaceDirectory: workspaceDir,
                    SpecTopic: canonicalTopic,
                    ComponentId: targetCompId,
                    SpecId: specId,
                    OutputSubdirectory: effectiveOutSubdir,
                    Format: command.Format,
                    Dpi: command.Dpi,
                    IncludeCaption: command.IncludeCaption,
                    ObfuscateLabels: isInteractiveOverlayTopic ? null : command.ObfuscateLabels,
                    EmitCoords: command.EmitCoords,
                    TableFormat: command.TableFormat,
                    MaskStyle: command.MaskStyle,
                    MaskColorHex: command.MaskColorHex,
                    TightLabelMasks: command.TightLabelMasks,
                    MaskPaddingPx: command.MaskPaddingPx,
                    SplitPanels: command.SplitPanels,
                    PreserveVectors: command.PreserveVectors,
                    LabelOverrides: item.LabelOverrides,
                    EquationLatex: resolvedLatex,
                    PreferEquationImage: preferEqImage,
                    Source: command.Source),
                cancellationToken);
            if (!applyRes.IsSuccess) return applyRes.Error!;

            latestSession = applyRes.Value.Draft;
            applied.Add(new BatchAppliedPdfItemResult(
                FigureId: item.FigureId,
                SpecTopic: canonicalTopic,
                ComponentId: targetCompId!,
                SpecId: specId,
                ImagePath: applyRes.Value.ImagePath));
        }

        tx.Commit();
        return Result<BatchApplyPdfItemsResponse>.Success(new BatchApplyPdfItemsResponse(applied.Count, applied, latestSession));
    }
}
