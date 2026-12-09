using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Relabel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Relabel;

public sealed class RelabelSpecModule : IContentSpecModule
{
    public static RelabelSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => RelabelSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("mode", "Mode", false,
        [
            new("reveal", "Reveal", "relabel-reveal"),
            new("bank", "Bank", "relabel-bank"),
            new("recall", "Recall", "relabel-recall")
        ]),
        new("style", "Mask", false,
        [
            new("solid", "Solid", "relabel-solid"),
            new("blur", "Blur", "relabel-blur"),
            new("pixelate", "Pixelate", "relabel-pixelate"),
            new("whiteout", "Whiteout", "relabel-whiteout")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::relabel{image=\"assets/fig.png\" mode=\"bank\" style=\"blur\"}` ... `:::` with `prompt:` and `boxes:` (or `masks=\"assets/fig.masks.json\"`).";
    public string MarkdownStarter => ":::relabel{image=\"assets/placeholder.png\" mode=\"bank\" style=\"blur\"}\nprompt: Identify the labeled structures.\nboxes:\n  - label: \"Structure A\"\n    rect: [0.15, 0.2, 0.25, 0.1]\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "relabel",
            CompactSignature: """
                // Question: relabel (single unmasked image + normalized [0..1] overlay boxes via inline YAML/JSON, .masks.json, or melomg .meta.json)
                { type:"relabel", ref?:string, imagePath:string, prompt?:string, mode?:"reveal"|"bank"|"recall", style?:"solid"|"blur"|"pixelate"|"whiteout", masksPath?:string, include?:string[], boxes?:[{label:string,aliases?:string[],rect?:[x,y,w,h],x?:number,y?:number,w?:number,h?:number}], distractors?:string[], fuzzy?:bool, caseSensitive?:bool, explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::relabel{image="assets/fig.png" masks?="assets/fig.masks.json" mode="bank" style="blur"}\nprompt: ...\ninclude: ["A","B"]\n:::
                // melomg handoff: extract unmasked PNG with 'melomg extract ... --no-masks' for image=, and pair with a .masks.json or masked-pass '--mask-all --meta' .meta.json sidecar.
                """,
            Command: "Inside quiz.questions[] or :::relabel{...} in Markdown",
            Summary: "Interactive image-occlusion and diagram relabeling with reveal, word-bank, and typed recall modes over one unmasked image.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("relabel"),
                SpecModuleHelpers.RefField,
                new("imagePath", "string", true, "Relative path to the single unmasked diagram image (Markdown attr: image= or imagePath=)."),
                new("prompt", "string", false, "Optional prompt/instruction Markdown/KaTeX."),
                new("mode", "string", false, "Interaction mode (default 'bank').", ["reveal", "bank", "recall"]),
                new("style", "string", false, "Occlusion box style (default 'solid').", ["solid", "blur", "pixelate", "whiteout"]),
                new("masksPath", "string", false, "Optional sidecar (.masks.json or melomg --mask-all --meta .meta.json; alias: masks). Mutually exclusive with inline 'boxes'."),
                new("include", "array<string>", false, "Optional label filter applied to sidecar boxes (case-insensitive exact then substring)."),
                new("boxes", "array<relabelBox>", false, "Inline boxes with normalized 0..1 image-fraction coordinates ({label, aliases?, rect:[x,y,w,h] or x/y/w/h where 0<=x,y<1, w,h>0, x+w<=1, y+h<=1}). Mutually exclusive with masksPath."),
                new("distractors", "array<string>", false, "Optional decoy labels added to the shuffled bank in 'bank' mode."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 in 'recall' mode (default true)."),
                new("caseSensitive", "boolean", false, "Require exact case match in 'recall' mode (default false)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "relabel",
                imagePath = "assets/nephron.png",
                prompt = "Identify the nephron segments.",
                mode = "bank",
                style = "blur",
                distractors = new[] { "Collecting duct" },
                boxes = new object[]
                {
                    new { label = "Proximal convoluted tubule", aliases = new[] { "PCT" }, rect = new[] { 0.12, 0.24, 0.18, 0.06 } },
                    new { label = "Glomerulus", rect = new[] { 0.45, 0.15, 0.14, 0.05 } }
                }
            },
            Scope: "content",
            Category: "question");

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<RelabelImagePayload>(pq, "Relabel", context, out var p)) return;
        await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
        if (!Phase2PayloadRules.IsValidRelabelMode(p.Mode))
            context.AddError("Lint.InvalidRelabelMode", pq.Id, $"Invalid relabel mode '{p.Mode}'. Supported modes: 'reveal', 'bank', 'recall'.");
        if (!Phase2PayloadRules.IsValidRelabelStyle(p.Style))
            context.AddError("Lint.InvalidRelabelStyle", pq.Id, $"Invalid relabel style '{p.Style}'. Supported styles: 'solid', 'blur', 'pixelate', 'whiteout'.");
        if (p.Boxes is null || p.Boxes.Count == 0)
        {
            context.AddError("Lint.EmptyRelabelBoxes", pq.Id, "Relabel question must define at least 1 overlay box.");
            return;
        }
        for (int i = 0; i < p.Boxes.Count; i++)
        {
            var box = p.Boxes[i];
            if (box is null)
            {
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"Relabel box #{i + 1} is null.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(box.Label))
                context.AddError("Lint.EmptyRelabelLabel", pq.Id, $"Relabel box #{i + 1} has an empty label.");
            if (!Phase2PayloadRules.HasValidRelabelBoxBounds(box))
                context.AddError("Lint.InvalidRelabelBoxBounds", pq.Id, $"Relabel box #{i + 1} ('{box.Label}') has out-of-bounds coordinates [x={box.X}, y={box.Y}, w={box.W}, h={box.H}]. Coordinates must stay within 0..1 with x+w<=1 and y+h<=1.");
        }
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) && rel is not null)
        {
            obj["imagePath"] = rel.ImagePath ?? string.Empty;
            SpecModuleHelpers.AddIfNotEmpty(obj, "prompt", rel.Prompt);
            obj["mode"] = rel.Mode;
            obj["style"] = rel.Style;
            var boxesArr = new JsonArray();
            foreach (var b in rel.Boxes ?? [])
            {
                var bObj = new JsonObject { ["label"] = b.Label };
                if (b.Aliases is { Count: > 0 })
                    bObj["aliases"] = SpecModuleHelpers.ToStringArray(b.Aliases);
                bObj["rect"] = new JsonArray(b.X, b.Y, b.W, b.H);
                boxesArr.Add(bObj);
            }
            obj["boxes"] = boxesArr;
            if (rel.Distractors is { Count: > 0 })
                obj["distractors"] = SpecModuleHelpers.ToStringArray(rel.Distractors);
            obj["fuzzy"] = rel.Fuzzy;
            obj["caseSensitive"] = rel.CaseSensitive;
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", rel.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(rel?.ImagePath ?? string.Empty)}\"");
        attrs.Add($"mode=\"{rel?.Mode ?? "bank"}\"");
        attrs.Add($"style=\"{rel?.Style ?? "solid"}\"");
        if (rel is not null)
        {
            if (!rel.Fuzzy) attrs.Add("fuzzy=false");
            if (rel.CaseSensitive) attrs.Add("caseSensitive=true");
        }
        sb.AppendLine($"{fence}relabel{{{string.Join(' ', attrs)}}}");
        if (!string.IsNullOrWhiteSpace(rel?.Prompt)) SpecModuleHelpers.AppendYamlField(sb, "", "prompt", rel.Prompt);
        if (rel?.Distractors is { Count: > 0 })
        {
            sb.AppendLine("distractors:");
            foreach (var d in rel.Distractors) sb.AppendLine($"  - {SpecModuleHelpers.YamlQuote(d)}");
        }
        sb.AppendLine("boxes:");
        foreach (var b in rel?.Boxes ?? [])
        {
            sb.AppendLine($"  - label: {SpecModuleHelpers.YamlQuote(b.Label)}");
            if (b.Aliases is { Count: > 0 })
                sb.AppendLine($"    aliases: [{string.Join(", ", b.Aliases.Select(SpecModuleHelpers.YamlQuote))}]");
            sb.AppendLine(FormattableString.Invariant($"    rect: [{b.X:G}, {b.Y:G}, {b.W:G}, {b.H:G}]"));
        }
        SpecModuleHelpers.AppendExplanationAndLayout(sb, rel?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "imagePath", "prompt", "mode", "style", "boxes", "distractors", "fuzzy", "caseSensitive", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        if (topKeyLower is "fuzzy" or "casesensitive" && !string.Equals(rawValue.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return SpecPatchHelpers.TryParseBoolSetValue(rawValue, out parsedValue);
        parsedValue = null;
        return false;
    }

    public async Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var current) || current is null)
            return new Error("Patch.InvalidValue", "Existing relabel question has corrupted payload JSON.", ErrorType.Validation);

        var imagePath = current.ImagePath;
        var prompt = current.Prompt;
        var mode = current.Mode;
        var style = current.Style;
        var boxes = current.Boxes ?? [];
        var distractors = current.Distractors ?? [];
        var fuzzy = current.Fuzzy;
        var caseSensitive = current.CaseSensitive;
        var explanation = current.Explanation;

        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgNode))
        {
            var imgRes = await context.CopyPatchedImageAsync(imgNode, "imagePath", allowNull: false, "'imagePath' must be a non-empty string for relabel questions.", ct);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            imagePath = imgRes.Value!;
        }
        if (SpecPatchHelpers.TryReadNullableString(patch, "prompt", out var prVal, out var prErr)) prompt = prVal;
        else if (prErr is not null) return prErr;
        if (SpecPatchHelpers.TryGetProp(patch, "mode", out var modeNode))
        {
            if (modeNode is null || modeNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'mode' must be 'reveal', 'bank', or 'recall'.", ErrorType.Validation, Path: "mode");
            var normMode = Phase2PayloadRules.NormalizeRelabelMode(modeNode.GetValue<string>());
            if (!Phase2PayloadRules.IsValidRelabelMode(normMode))
                return new Error("Patch.InvalidValue", $"Invalid relabel mode '{normMode}'. Use 'reveal', 'bank', or 'recall'.", ErrorType.Validation, Path: "mode");
            mode = normMode;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "style", out var styleNode))
        {
            if (styleNode is null || styleNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'style' must be 'solid', 'blur', 'pixelate', or 'whiteout'.", ErrorType.Validation, Path: "style");
            var normStyle = Phase2PayloadRules.NormalizeRelabelStyle(styleNode.GetValue<string>());
            if (!Phase2PayloadRules.IsValidRelabelStyle(normStyle))
                return new Error("Patch.InvalidValue", $"Invalid relabel style '{normStyle}'. Use 'solid', 'blur', 'pixelate', or 'whiteout'.", ErrorType.Validation, Path: "style");
            style = normStyle;
        }
        if (SpecPatchHelpers.TryReadBool(patch, "fuzzy", out var fVal, out var fErr)) fuzzy = fVal;
        else if (fErr is not null) return fErr;
        if (SpecPatchHelpers.TryReadBool(patch, "caseSensitive", out var csVal, out var csErr)) caseSensitive = csVal;
        else if (csErr is not null) return csErr;
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return expErr;
        if (SpecPatchHelpers.TryReadStringArray(patch, "distractors", allowNull: true, allowEmpty: true, out var parsedDist, out var distErr))
            distractors = (parsedDist ?? []).Where(s => !string.IsNullOrEmpty(s)).ToList();
        else if (distErr is not null) return distErr;

        if (SpecPatchHelpers.TryGetProp(patch, "boxes", out var boxesNode))
        {
            if (boxesNode is not JsonArray boxesArr || boxesArr.Count == 0)
                return new Error("Patch.InvalidValue", "'boxes' must be a non-empty array of box objects.", ErrorType.Validation, Path: "boxes");

            var allowedBoxKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index", "label", "aliases", "rect", "x", "y", "w", "h" };
            var parsedBoxes = new List<RelabelBox>(boxesArr.Count);
            for (int bIdx = 0; bIdx < boxesArr.Count; bIdx++)
            {
                if (boxesArr[bIdx] is not JsonObject bObj)
                    return new Error("Patch.InvalidValue", $"Relabel box at index {bIdx} must be a JSON object.", ErrorType.Validation, Path: "boxes");
                foreach (var kv in bObj)
                {
                    if (!allowedBoxKeys.Contains(kv.Key))
                        return new Error("Patch.UnknownField", $"Unknown field '{kv.Key}' on relabel box.", ErrorType.Validation, Path: "boxes");
                }

                var lbl = SpecPatchHelpers.TryGetProp(bObj, "label", out var lNode) && lNode?.GetValueKind() == JsonValueKind.String
                    ? lNode.GetValue<string>().Trim()
                    : string.Empty;
                if (string.IsNullOrEmpty(lbl))
                    return new Error("Patch.InvalidValue", $"Relabel box at index {bIdx} requires non-empty 'label'.", ErrorType.Validation, Path: "boxes");

                var aliases = new List<string>();
                if (SpecPatchHelpers.TryReadStringArray(bObj, "aliases", allowNull: true, allowEmpty: true, out var alParsed, out var alErr))
                {
                    if (alParsed is not null)
                        aliases.AddRange(alParsed.Where(s => !string.IsNullOrEmpty(s)));
                }
                else if (alErr is not null)
                {
                    return new Error("Patch.InvalidValue", "'aliases' on relabel box must be an array of strings.", ErrorType.Validation, Path: "boxes");
                }

                var rectRes = SpecPatchHelpers.ReadNormalizedRect(bObj, $"boxes[{bIdx}]");
                if (!rectRes.IsSuccess) return rectRes.Error!;

                var candidate = new RelabelBox(bIdx + 1, lbl, aliases, rectRes.Value.X, rectRes.Value.Y, rectRes.Value.W, rectRes.Value.H);
                if (!Phase2PayloadRules.ValidateRelabelBox(candidate))
                    return new Error("Patch.InvalidValue", $"Relabel box at index {bIdx} coordinates are out of normalized [0..1] bounds.", ErrorType.Validation, Path: "boxes");
                parsedBoxes.Add(candidate);
            }
            boxes = parsedBoxes;
        }

        return pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new RelabelImagePayload(
            imagePath, prompt, mode, style, boxes, distractors, fuzzy, caseSensitive, explanation)));
    }
}
