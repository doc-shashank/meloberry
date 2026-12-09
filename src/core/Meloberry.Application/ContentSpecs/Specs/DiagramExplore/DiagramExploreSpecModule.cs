using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.DiagramExplore;

namespace Meloberry.Application.ContentSpecs.Specs.DiagramExplore;

public sealed class DiagramExploreSpecModule : IContentSpecModule
{
    public static DiagramExploreSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => DiagramExploreSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public string MarkdownHint => "Wrap in `:::diagram-explore{image=\"assets/fig.png\"}` with `boxes:` YAML (or `masks=\"assets/fig.masks.json\"` + `- Label: Explanation`).";
    public string MarkdownStarter => ":::diagram-explore{image=\"assets/placeholder.png\"}\nboxes:\n  - label: \"Structure A\"\n    rect: [0.15, 0.2, 0.25, 0.1]\n    note: \"Describe this structure.\"\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "diagram-explore",
            CompactSignature: """
                // Article block: diagram-explore (interactive hotspot explorer over one unmasked image + .masks.json / melomg .meta.json or inline boxes)
                { kind:"diagram-explore", ref?:string, imagePath:string, title?:string, caption?:string, alt?:string, masksPath?:string, hotspots:[{label:string,note:string,rect?:[x,y,w,h],x?:number,y?:number,w?:number,h?:number}] }
                // Markdown: :::diagram-explore{image="assets/fig.png" masks?="assets/fig.masks.json" title?="..."}\n- Label: Annotation Markdown\n:::
                """,
            Command: "Inside article.blocks[] or :::diagram-explore{...} in Markdown",
            Summary: "Interactive anatomical/conceptual diagram with clickable normalized hotspots revealing Markdown/KaTeX annotation cards.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("diagram-explore"),
                SpecModuleHelpers.RefField,
                new("imagePath", "string", true, "Relative path to the unmasked diagram image."),
                new("title", "string", false, "Optional explorer title."),
                new("caption", "string", false, "Optional caption."),
                new("alt", "string", false, "Optional alt text."),
                new("masksPath", "string", false, "Optional .masks.json or melomg .meta.json sidecar (hotspots specify {label, note} matched case-insensitively)."),
                new("hotspots", "array<diagramHotspot>", true, "Non-empty list of hotspot annotations ({label, note, rect:[x,y,w,h] or x/y/w/h if no masksPath}). Coordinates must be normalized 0..1 image fractions (0<=x,y<1, w,h>0, x+w<=1, y+h<=1 — not pixels). Note: in mby_builder.py / Markdown YAML this field is named 'boxes'."),
            ],
            Example: new
            {
                kind = "diagram-explore",
                imagePath = "assets/nephron.png",
                title = "Nephron Explorer",
                hotspots = new[]
                {
                    new { label = "Glomerulus", note = "Filters plasma.", rect = new[] { 0.15, 0.2, 0.2, 0.12 } }
                }
            },
            Scope: "content",
            Category: "block");

    public async Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (!Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var p) || p is null)
        {
            context.AddError("Lint.InvalidDiagramExplorePayload", block.Id, "Diagram Explorer block has missing or invalid payload JSON.");
            return;
        }
        var imgPath = !string.IsNullOrWhiteSpace(p.ImagePath) ? p.ImagePath : block.ImagePath;
        await context.CheckImageAssetAsync(imgPath, $"{block.Id}:image", ct);
        if (p.Hotspots is null || p.Hotspots.Count == 0)
        {
            context.AddError("Lint.EmptyDiagramHotspots", block.Id, "Diagram Explorer block must define at least 1 annotated hotspot.");
            return;
        }
        if (p.Hotspots.Count > Phase3PayloadRules.MaxHotspots)
            context.AddWarning("Lint.ExcessiveDiagramHotspots", block.Id, $"Diagram Explorer block has {p.Hotspots.Count} hotspots (recommended max {Phase3PayloadRules.MaxHotspots}).");
        for (int i = 0; i < p.Hotspots.Count; i++)
        {
            var hs = p.Hotspots[i];
            if (hs is null)
            {
                context.AddError("Lint.InvalidDiagramExplorePayload", block.Id, $"Diagram hotspot #{i + 1} is null.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(hs.Label))
                context.AddError("Lint.EmptyDiagramHotspotLabel", block.Id, $"Diagram hotspot #{i + 1} has an empty label.");
            if (string.IsNullOrWhiteSpace(hs.Note))
                context.AddError("Lint.EmptyDiagramHotspotNote", block.Id, $"Diagram hotspot #{i + 1} ('{hs.Label}') has an empty annotation note.");
            if (!Phase3PayloadRules.HasValidHotspotBounds(hs))
                context.AddError("Lint.InvalidDiagramHotspotBounds", block.Id, $"Diagram hotspot #{i + 1} ('{hs.Label}') has out-of-bounds rect [{hs.X}, {hs.Y}, {hs.W}, {hs.H}]. Coordinates must stay in 0..1 with x+w<=1 and y+h<=1.");
        }
    }

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "diagram-explore" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        if (Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag) && diag is not null)
        {
            var imgPath = !string.IsNullOrWhiteSpace(block.ImagePath) ? block.ImagePath : diag.ImagePath;
            obj["imagePath"] = imgPath ?? string.Empty;
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", diag.Title ?? block.CalloutTitle);
            SpecModuleHelpers.AddIfNotEmpty(obj, "caption", diag.Caption ?? block.Caption);
            SpecModuleHelpers.AddIfNotEmpty(obj, "alt", block.Alt);
            var hotspotsArr = new JsonArray();
            foreach (var hs in diag.Hotspots ?? [])
            {
                hotspotsArr.Add(new JsonObject
                {
                    ["label"] = hs.Label,
                    ["note"] = hs.Note,
                    ["rect"] = new JsonArray(hs.X, hs.Y, hs.W, hs.H)
                });
            }
            obj["hotspots"] = hotspotsArr;
        }
        else
        {
            obj["imagePath"] = block.ImagePath ?? string.Empty;
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", block.CalloutTitle);
            SpecModuleHelpers.AddIfNotEmpty(obj, "caption", block.Caption);
            SpecModuleHelpers.AddIfNotEmpty(obj, "alt", block.Alt);
            obj["hotspots"] = new JsonArray();
        }
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block)
    {
        var attrs = new List<string>();
        if (!string.IsNullOrWhiteSpace(block.RefKey)) attrs.Add($"ref=\"{block.RefKey}\"");
        Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag);
        var img = !string.IsNullOrWhiteSpace(block.ImagePath) ? block.ImagePath : (diag?.ImagePath ?? string.Empty);
        attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(img)}\"");
        var title = diag?.Title ?? block.CalloutTitle;
        var caption = diag?.Caption ?? block.Caption;
        if (!string.IsNullOrWhiteSpace(title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(title)}\"");
        if (!string.IsNullOrWhiteSpace(caption)) attrs.Add($"caption=\"{SpecModuleHelpers.EscapeAttr(caption)}\"");
        if (!string.IsNullOrWhiteSpace(block.Alt)) attrs.Add($"alt=\"{SpecModuleHelpers.EscapeAttr(block.Alt)}\"");

        var sb = new StringBuilder();
        sb.AppendLine($":::diagram-explore{{{string.Join(' ', attrs)}}}");
        sb.AppendLine("boxes:");
        foreach (var hs in diag?.Hotspots ?? [])
        {
            sb.AppendLine($"  - label: {SpecModuleHelpers.YamlQuote(hs.Label)}");
            SpecModuleHelpers.AppendYamlField(sb, "    ", "note", hs.Note);
            sb.AppendLine(FormattableString.Invariant($"    rect: [{hs.X:G}, {hs.Y:G}, {hs.W:G}, {hs.H:G}]"));
        }
        sb.Append(":::");
        return sb.ToString();
    }
}
