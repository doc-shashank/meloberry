using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Relabel;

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
}
