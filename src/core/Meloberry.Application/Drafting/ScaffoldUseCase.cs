using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record GenerateScaffoldCommand(
    string? InputFilePath = null,
    string? InlineJson = null,
    string Format = "md",
    string? OutputPath = null,
    bool StageForApply = false,
    bool AllowPlaceholders = false,
    string? BaseDirectoryOverride = null,
    bool IsPreset = false);

public sealed record GeneratedScaffoldResult(
    string Format,
    string Slug,
    string? RawJson = null,
    IReadOnlyDictionary<string, string>? MarkdownFiles = null,
    string? WrittenPath = null,
    bool RequiresPlaceholderImage = false,
    IReadOnlyList<string>? ReferencedAssetPaths = null,
    IReadOnlyList<string>? PlaceholderSpecsUsed = null,
    IReadOnlyList<string>? Warnings = null,
    string? ApplySourcePath = null,
    string? ApplyAssetBaseDirectory = null,
    string? TempStageDirectory = null);

public sealed class GenerateScaffoldHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IChainTransactionManager? transactionManager = null,
    IDeclarativeSpecLoader? specLoader = null)
{
    private static readonly JsonSerializerOptions ReadOptions = MeloberryJsonOptions.LenientCamelCase;

    public async Task<Result<GeneratedScaffoldResult>> HandleAsync(GenerateScaffoldCommand command, CancellationToken cancellationToken = default)
    {
        var format = string.IsNullOrWhiteSpace(command.Format) ? "md" : command.Format.Trim().ToLowerInvariant();
        if (format is not ("md" or "json"))
            return new Error("Cli.InvalidArgs", $"Invalid --format '{command.Format}'. Use 'md' or 'json'.", ErrorType.Validation);

        string rawInput;
        string baseDir = !string.IsNullOrWhiteSpace(command.BaseDirectoryOverride)
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.BaseDirectoryOverride)
            : workingDirectoryProvider.GetCurrentDirectory();

        if (command.InlineJson is not null)
        {
            rawInput = command.InlineJson.TrimStart('\uFEFF');
        }
        else if (!string.IsNullOrWhiteSpace(command.InputFilePath) && File.Exists(command.InputFilePath))
        {
            rawInput = (await File.ReadAllTextAsync(command.InputFilePath, cancellationToken)).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(command.BaseDirectoryOverride))
                baseDir = Path.GetDirectoryName(Path.GetFullPath(command.InputFilePath)) ?? baseDir;
        }
        else
        {
            return new Error("Json.FileNotFound", $"Blueprint file '{command.InputFilePath}' was not found.", ErrorType.NotFound);
        }

        if (string.IsNullOrWhiteSpace(rawInput))
            return new Error("Scaffold.InvalidBlueprint", "Scaffold blueprint JSON cannot be empty.", ErrorType.Validation);

        bool isPreset = command.IsPreset ||
            (!string.IsNullOrWhiteSpace(command.InputFilePath) &&
             command.InputFilePath.Trim().EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase));
        var normRes = isPreset
            ? ParsePresetBlueprint(rawInput, command.AllowPlaceholders)
            : ParseDraftBlueprint(rawInput, command.AllowPlaceholders);
        if (!normRes.IsSuccess) return normRes.Error!;
        var blueprint = normRes.Value;

        var loadedMd = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in blueprint.Components)
        {
            if (comp.OrderedItems is null) continue;
            foreach (var inst in comp.OrderedItems)
            {
                if (inst.Content?.Mode != BlueprintContentMode.MarkdownFile || string.IsNullOrWhiteSpace(inst.Content.MarkdownFilePath))
                    continue;

                var rel = inst.Content.MarkdownFilePath.Replace('\\', '/').Trim();
                if (!PathConfinement.TryResolveInside(baseDir, rel, out var fullMd))
                    return new Error("Scaffold.PathEscapesWorkspace", $"Markdown path '{rel}' escapes blueprint directory.", ErrorType.Validation);
                if (File.Exists(fullMd))
                    loadedMd[rel] = await File.ReadAllTextAsync(fullMd, cancellationToken);
            }
        }

        Dictionary<string, JsonNode>? preParsedJsonSpecs = null;
        if (format == "json" && specLoader is not null)
        {
            preParsedJsonSpecs = await PreParseAuthoredJsonSpecsAsync(blueprint, loadedMd, cancellationToken);
        }

        var genRes = format == "md"
            ? ScaffoldGenerator.GenerateMarkdown(blueprint, loadedMd, blueprint.AllowPlaceholders)
            : ScaffoldGenerator.GenerateJson(blueprint, loadedMd, blueprint.AllowPlaceholders, preParsedJsonSpecs);
        if (!genRes.IsSuccess) return genRes.Error!;
        var generated = genRes.Value;

        if (!blueprint.AllowPlaceholders && generated.MissingContentSpecs.Count > 0)
        {
            return new Error(
                "Scaffold.MissingContent",
                $"{generated.MissingContentSpecs.Count} spec(s) are missing content. Provide content or pass --placeholders.",
                ErrorType.Validation,
                Data: generated.MissingContentSpecs);
        }

        string? writtenPath = null;
        string? tempStageDir = null;
        bool succeeded = false;
        try
        {
            if (format == "md")
            {
                string? targetDir = !string.IsNullOrWhiteSpace(command.OutputPath)
                    ? Path.GetFullPath(command.OutputPath)
                    : (command.StageForApply ? Path.Combine(Path.GetTempPath(), $"mby_scaffold_{Guid.NewGuid():N}") : null);

                if (!string.IsNullOrWhiteSpace(targetDir))
                {
                    if (string.IsNullOrWhiteSpace(command.OutputPath)) tempStageDir = targetDir;
                    else transactionManager?.NotifyDirectoryMutating(targetDir);

                    Directory.CreateDirectory(targetDir);
                    foreach (var (fileName, content) in generated.MarkdownFiles!)
                        await File.WriteAllTextAsync(Path.Combine(targetDir, fileName), content, cancellationToken);

                    await MaterializeAssetsIntoDirectoryAsync(targetDir, baseDir, generated.ReferencedAssetPaths, generated.RequiresPlaceholderImage, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(command.OutputPath))
                        writtenPath = targetDir;
                }

                succeeded = true;
                return new GeneratedScaffoldResult(
                    "md",
                    generated.Slug,
                    MarkdownFiles: generated.MarkdownFiles,
                    WrittenPath: writtenPath,
                    RequiresPlaceholderImage: generated.RequiresPlaceholderImage,
                    ReferencedAssetPaths: generated.ReferencedAssetPaths.Count > 0 ? generated.ReferencedAssetPaths : null,
                    PlaceholderSpecsUsed: generated.PlaceholderSpecsUsed.Count > 0 ? generated.PlaceholderSpecsUsed : null,
                    Warnings: generated.Warnings.Count > 0 ? generated.Warnings : null,
                    ApplySourcePath: targetDir,
                    ApplyAssetBaseDirectory: targetDir,
                    TempStageDirectory: tempStageDir);
            }

            // format == "json"
            string? assetBaseForApply = baseDir;
            if (!string.IsNullOrWhiteSpace(command.OutputPath))
            {
                var trimmed = command.OutputPath.Trim();
                bool isDir = trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar) || Directory.Exists(trimmed);
                var fullOut = Path.GetFullPath(trimmed);
                var jsonFile = isDir ? Path.Combine(fullOut, $"{generated.Slug}.json") : fullOut;
                var parentDir = Path.GetDirectoryName(jsonFile)!;
                transactionManager?.BackupFileForRollback(jsonFile);
                transactionManager?.NotifyDirectoryMutating(Path.Combine(parentDir, "assets"));
                Directory.CreateDirectory(parentDir);
                await File.WriteAllTextAsync(jsonFile, generated.RawJson!, cancellationToken);
                await MaterializeAssetsIntoDirectoryAsync(parentDir, baseDir, generated.ReferencedAssetPaths, generated.RequiresPlaceholderImage, cancellationToken);
                writtenPath = jsonFile;
                assetBaseForApply = parentDir;
            }
            else if (command.StageForApply && (generated.RequiresPlaceholderImage || generated.ReferencedAssetPaths.Count > 0))
            {
                tempStageDir = Path.Combine(Path.GetTempPath(), $"mby_scaffold_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempStageDir);
                await MaterializeAssetsIntoDirectoryAsync(tempStageDir, baseDir, generated.ReferencedAssetPaths, generated.RequiresPlaceholderImage, cancellationToken);
                assetBaseForApply = tempStageDir;
            }

            succeeded = true;
            return new GeneratedScaffoldResult(
                "json",
                generated.Slug,
                RawJson: generated.RawJson,
                WrittenPath: writtenPath,
                RequiresPlaceholderImage: generated.RequiresPlaceholderImage,
                ReferencedAssetPaths: generated.ReferencedAssetPaths.Count > 0 ? generated.ReferencedAssetPaths : null,
                PlaceholderSpecsUsed: generated.PlaceholderSpecsUsed.Count > 0 ? generated.PlaceholderSpecsUsed : null,
                Warnings: generated.Warnings.Count > 0 ? generated.Warnings : null,
                ApplySourcePath: null,
                ApplyAssetBaseDirectory: assetBaseForApply,
                TempStageDirectory: tempStageDir);
        }
        finally
        {
            if (!succeeded)
                TemporaryWorkspaceCleanup.TryDeleteDirectory(tempStageDir);
        }
    }

    private static Result<NormalizedBlueprint> ParsePresetBlueprint(string rawJson, bool cliAllowPlaceholders)
    {
        try
        {
            var preset = JsonSerializer.Deserialize<MbyPresetFile>(rawJson, ReadOptions);
            if (preset is null)
                return new Error("Scaffold.InvalidBlueprint", "Invalid '.mbypreset' blueprint JSON.", ErrorType.Validation);

            if (preset.Scope == PresetFileScope.Component)
            {
                if (string.IsNullOrWhiteSpace(preset.Name))
                    return new Error("Scaffold.InvalidBlueprint", "Component '.mbypreset' requires a non-empty 'name'.", ErrorType.Validation);
                if (preset.ComponentPreset is null)
                    return new Error("Scaffold.InvalidBlueprint", "Component '.mbypreset' requires 'componentPreset'.", ErrorType.Validation);
                return new NormalizedBlueprint(preset.Name, preset.Description, [preset.ComponentPreset], cliAllowPlaceholders);
            }

            if (preset.WorkflowPreset is null)
                return new Error("Scaffold.InvalidBlueprint", "Workflow '.mbypreset' requires 'workflowPreset'.", ErrorType.Validation);
            if (string.IsNullOrWhiteSpace(preset.WorkflowPreset.Name))
                return new Error("Scaffold.InvalidBlueprint", "Workflow '.mbypreset' requires a non-empty 'workflowPreset.name'.", ErrorType.Validation);

            var wf = preset.WorkflowPreset;
            return new NormalizedBlueprint(wf.Name, wf.Description, wf.Components ?? [], cliAllowPlaceholders);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid scaffold preset JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }

    private static Result<NormalizedBlueprint> ParseDraftBlueprint(string rawJson, bool cliAllowPlaceholders)
    {
        try
        {
            var draft = JsonSerializer.Deserialize<PromptDraftBlueprint>(rawJson, ReadOptions);
            if (draft is null)
                return new Error("Scaffold.InvalidBlueprint", "Invalid PromptDraft blueprint JSON.", ErrorType.Validation);

            var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();
            var comps = draft.Components ?? [];
            return new NormalizedBlueprint(
                title,
                draft.Description,
                comps,
                cliAllowPlaceholders || draft.AllowPlaceholdersOnFinalize);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid scaffold blueprint JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }

    private static async Task MaterializeAssetsIntoDirectoryAsync(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string> relativeAssets,
        bool requiresPlaceholderImage,
        CancellationToken ct)
    {
        if (requiresPlaceholderImage)
        {
            var phPath = Path.Combine(destDir, "assets", "placeholder.png");
            Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
            if (!File.Exists(phPath))
                await File.WriteAllBytesAsync(phPath, ScaffoldGenerator.PlaceholderPngBytes, ct);
        }

        foreach (var rel in relativeAssets)
        {
            if (PathConfinement.TryResolveInside(sourceBaseDir, rel, out var srcFull) && File.Exists(srcFull) &&
                PathConfinement.TryResolveInside(destDir, rel, out var dstFull))
            {
                if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
                File.Copy(srcFull, dstFull, overwrite: true);
            }
        }
    }

    private async Task<Dictionary<string, JsonNode>> PreParseAuthoredJsonSpecsAsync(
        NormalizedBlueprint blueprint,
        IReadOnlyDictionary<string, string> loadedMd,
        CancellationToken ct)
    {
        var result = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        if (specLoader is null) return result;

        foreach (var comp in blueprint.Components)
        {
            if (comp.OrderedItems is null) continue;
            foreach (var inst in comp.OrderedItems)
            {
                if (inst.Content is null) continue;
                string? rawBody = inst.Content.Mode switch
                {
                    BlueprintContentMode.RawText => inst.Content.RawText,
                    BlueprintContentMode.MarkdownFile when !string.IsNullOrWhiteSpace(inst.Content.MarkdownFilePath)
                        && loadedMd.TryGetValue(inst.Content.MarkdownFilePath.Replace('\\', '/').Trim(), out var md) => md,
                    BlueprintContentMode.ImageFile when !string.IsNullOrWhiteSpace(inst.Content.RawText) => inst.Content.RawText,
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(rawBody)) continue;

                var trimmed = rawBody.TrimStart('\uFEFF').Trim();
                var key = $"{comp.Id}:{inst.Id}";

                var parsedRes = await specLoader.ParseFragmentAsync(
                    inst.Topic,
                    trimmed,
                    inst.Subtype,
                    inst.Content.ImagePath,
                    inst.Content.Caption,
                    inst.Content.AltText,
                    ct);
                if (!parsedRes.IsSuccess) continue;

                var spec = parsedRes.Value;
                if (string.Equals(inst.Topic, "link", StringComparison.OrdinalIgnoreCase) && spec.Links is { Count: > 0 })
                {
                    result[key] = ConvertLinkCardToJson(spec.Links[0]);
                }
                else if (spec.Blocks is { Count: > 0 })
                {
                    result[key] = ConvertArticleBlockToJson(spec.Blocks[0]);
                }
                else if (spec.Questions is { Count: > 0 })
                {
                    result[key] = ConvertQuestionToJson(spec.Questions[0]);
                }
            }
        }

        return result;
    }

    private static JsonObject ConvertLinkCardToJson(DeclarativeLinkCardSpec link)
    {
        var obj = new JsonObject
        {
            ["id"] = link.Id,
            ["title"] = link.Title,
            ["text"] = link.Text
        };
        if (!string.IsNullOrWhiteSpace(link.ImagePath)) obj["imagePath"] = link.ImagePath;
        return obj;
    }

    private static JsonObject ConvertArticleBlockToJson(DeclarativeArticleBlockSpec block)
    {
        var obj = new JsonObject { ["kind"] = block.Kind };
        if (!string.IsNullOrWhiteSpace(block.Text)) obj["text"] = block.Text;
        if (!string.IsNullOrWhiteSpace(block.ImagePath)) obj["imagePath"] = block.ImagePath;
        if (!string.IsNullOrWhiteSpace(block.Ref)) obj["ref"] = block.Ref;
        if (!string.IsNullOrWhiteSpace(block.Caption)) obj["caption"] = block.Caption;
        if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt;
        if (!string.IsNullOrWhiteSpace(block.Tone)) obj["tone"] = block.Tone;
        if (!string.IsNullOrWhiteSpace(block.Title)) obj["title"] = block.Title;
        MergeBlockPayloadJson(obj, block.Kind, block.PayloadJson);
        return obj;
    }

    private static JsonObject ConvertQuestionToJson(JsonQuestionSpec q)
    {
        var obj = new JsonObject { ["type"] = q.Type };
        if (!string.IsNullOrWhiteSpace(q.Text)) obj["text"] = q.Text;
        if (q.MaxOptions.HasValue) obj["maxOptions"] = q.MaxOptions.Value;
        if (q.IsMultiCorrect) obj["isMultiCorrect"] = true;
        if (q.Options is { Count: > 0 })
        {
            var opts = new JsonArray();
            foreach (var o in q.Options)
            {
                var oo = new JsonObject { ["isCorrect"] = o.IsCorrect };
                if (!string.IsNullOrWhiteSpace(o.Text)) oo["text"] = o.Text;
                if (!string.IsNullOrWhiteSpace(o.ImagePath)) oo["imagePath"] = o.ImagePath;
                opts.Add(oo);
            }
            obj["options"] = opts;
        }
        if (q.Front is not null) obj["front"] = ConvertFlashcardSideToJson(q.Front);
        if (q.Back is not null) obj["back"] = ConvertFlashcardSideToJson(q.Back);
        if (!string.IsNullOrWhiteSpace(q.ImagePath)) obj["imagePath"] = q.ImagePath;
        if (!string.IsNullOrWhiteSpace(q.Explanation)) obj["explanation"] = q.Explanation;
        if (!string.IsNullOrWhiteSpace(q.Ref)) obj["ref"] = q.Ref;
        MergeQuestionPayloadJson(obj, q.Type, q.PayloadJson);
        if (q.SubQuestions is { Count: > 0 })
        {
            var subs = new JsonArray();
            foreach (var sq in q.SubQuestions)
                subs.Add(ConvertQuestionToJson(sq));
            obj["questions"] = subs;
        }
        return obj;
    }

    private static JsonObject ConvertFlashcardSideToJson(JsonFlashcardSideSpec side)
    {
        var obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(side.Text)) obj["text"] = side.Text;
        if (!string.IsNullOrWhiteSpace(side.ImagePath)) obj["imagePath"] = side.ImagePath;
        if (!string.IsNullOrWhiteSpace(side.TextPosition)) obj["position"] = side.TextPosition;
        return obj;
    }

    private static void MergeBlockPayloadJson(JsonObject target, string blockKind, string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return;
        if (JsonNode.Parse(payloadJson) is not JsonObject payloadObj) return;
        bool isDiagram = string.Equals(blockKind, "diagram-explore", StringComparison.OrdinalIgnoreCase);
        bool isReveal = string.Equals(blockKind, "reveal", StringComparison.OrdinalIgnoreCase);
        bool hasMasksPath = isDiagram &&
            payloadObj.TryGetPropertyValue("masksPath", out var masksNode) &&
            masksNode is JsonValue mv && mv.TryGetValue<string>(out var masksStr) &&
            !string.IsNullOrWhiteSpace(masksStr);

        foreach (var kv in payloadObj)
        {
            if (kv.Value is null || target.ContainsKey(kv.Key)) continue;

            if (isDiagram && string.Equals(kv.Key, "hotspots", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray hsArr)
            {
                var cleaned = new JsonArray();
                foreach (var item in hsArr)
                {
                    if (item is not JsonObject hsObj) continue;
                    var copy = (JsonObject)hsObj.DeepClone();
                    copy.Remove("index");
                    if (hasMasksPath)
                    {
                        copy.Remove("x"); copy.Remove("y"); copy.Remove("w"); copy.Remove("h");
                    }
                    else if (copy.TryGetPropertyValue("x", out var xn) && copy.TryGetPropertyValue("y", out var yn) &&
                             copy.TryGetPropertyValue("w", out var wn) && copy.TryGetPropertyValue("h", out var hn))
                    {
                        copy["rect"] = new JsonArray(xn!.DeepClone(), yn!.DeepClone(), wn!.DeepClone(), hn!.DeepClone());
                        copy.Remove("x"); copy.Remove("y"); copy.Remove("w"); copy.Remove("h");
                    }
                    cleaned.Add(copy);
                }
                target[kv.Key] = cleaned;
                continue;
            }

            if (isReveal && string.Equals(kv.Key, "steps", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray stepArr)
            {
                var cleaned = new JsonArray();
                foreach (var item in stepArr)
                {
                    if (item is not JsonObject stepObj) continue;
                    var copy = (JsonObject)stepObj.DeepClone();
                    copy.Remove("index");
                    cleaned.Add(copy);
                }
                target[kv.Key] = cleaned;
                continue;
            }

            target[kv.Key] = kv.Value.DeepClone();
        }
    }

    private static void MergeQuestionPayloadJson(JsonObject target, string questionType, string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return;
        if (JsonNode.Parse(payloadJson) is not JsonObject payloadObj) return;
        var qt = questionType.Trim().ToLowerInvariant();
        bool hasMasksPath = qt == "relabel" &&
            payloadObj.TryGetPropertyValue("masksPath", out var masksNode) &&
            masksNode is JsonValue mv && mv.TryGetValue<string>(out var masksStr) &&
            !string.IsNullOrWhiteSpace(masksStr);

        foreach (var kv in payloadObj)
        {
            if (kv.Value is null || target.ContainsKey(kv.Key)) continue;
            var key = kv.Key;

            if ((qt == "fill-blank" && string.Equals(key, "blanks", StringComparison.OrdinalIgnoreCase)) ||
                (qt == "spot-error" && string.Equals(key, "segments", StringComparison.OrdinalIgnoreCase)) ||
                (qt == "diff" && string.Equals(key, "specialCells", StringComparison.OrdinalIgnoreCase)) ||
                (qt == "case" && string.Equals(key, "questions", StringComparison.OrdinalIgnoreCase)))
                continue;

            if (qt == "relabel" && string.Equals(key, "boxes", StringComparison.OrdinalIgnoreCase))
            {
                if (hasMasksPath) continue;
                if (kv.Value is JsonArray boxArr)
                {
                    var cleaned = new JsonArray();
                    foreach (var item in boxArr)
                    {
                        if (item is not JsonObject boxObj) continue;
                        var copy = (JsonObject)boxObj.DeepClone();
                        copy.Remove("index");
                        if (copy.TryGetPropertyValue("x", out var xn) && copy.TryGetPropertyValue("y", out var yn) &&
                            copy.TryGetPropertyValue("w", out var wn) && copy.TryGetPropertyValue("h", out var hn))
                        {
                            copy["rect"] = new JsonArray(xn!.DeepClone(), yn!.DeepClone(), wn!.DeepClone(), hn!.DeepClone());
                            copy.Remove("x"); copy.Remove("y"); copy.Remove("w"); copy.Remove("h");
                        }
                        cleaned.Add(copy);
                    }
                    target["boxes"] = cleaned;
                    continue;
                }
            }
            if (qt == "classify" && string.Equals(key, "items", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray clsArr)
            {
                var cleaned = new JsonArray();
                foreach (var item in clsArr)
                {
                    if (item is not JsonObject itemObj) continue;
                    var copy = (JsonObject)itemObj.DeepClone();
                    copy.Remove("itemId");
                    cleaned.Add(copy);
                }
                target["items"] = cleaned;
                continue;
            }
            if (qt == "match" && string.Equals(key, "pairs", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray pairArr)
            {
                var cleaned = new JsonArray();
                foreach (var item in pairArr)
                {
                    if (item is not JsonObject pairObj) continue;
                    var copy = (JsonObject)pairObj.DeepClone();
                    copy.Remove("pairId");
                    cleaned.Add(copy);
                }
                target["pairs"] = cleaned;
                continue;
            }

            target[key] = kv.Value.DeepClone();
        }
    }
}
