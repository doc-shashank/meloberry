using Meloberry.Domain.ContentSpecs;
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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["diagramHotspot"] =
            [
                new("label", "string", true, "Hotspot label (matched against sidecar when masksPath is set, or displayed directly)."),
                new("note", "string", true, "Markdown/KaTeX annotation revealed when clicked."),
                new("rect", "array<number>", false, "Normalized [x, y, w, h] coordinates in 0..1 (required when no masksPath/rects)."),
                new("rects", "array<array<number>>", false, "Optional list of linked normalized [x, y, w, h] rects sharing one external badge and annotation."),
                new("masks", "array<string>", false, "Optional list of sidecar mask labels to link into one multi-rect hotspot when masksPath is set.")
            ]
        };
    public string AuthoringHint => "Provide imagePath and hotspots [{label, note, rect:[x,y,w,h] | rects:[[...], ...]}] (or masksPath + [{label, note, masks?:[...]}]).";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "diagram-explore",
            CompactSignature: """
                // Article spec: diagram-explore (interactive hotspot explorer over one unmasked image + mby pdf .meta.json or inline rect/rects)
                { id?:string, topic:"diagram-explore", data:{ imagePath:string, title?:string, caption?:string, alt?:string, masksPath?:string, hotspots:[{label:string,note:string,rect?:[x,y,w,h],rects?:[[x,y,w,h],...],masks?:string[]}] } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "Interactive anatomical/conceptual diagram with clickable normalized hotspots revealing Markdown/KaTeX annotation cards.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("diagram-explore"),
                new("imagePath", "string", true, "Relative path to the unmasked diagram image."),
                new("title", "string", false, "Optional explorer title."),
                new("caption", "string", false, "Optional caption."),
                new("alt", "string", false, "Optional alt text."),
                new("masksPath", "string", false, "Optional .meta.json sidecar (hotspots specify {label, note} matched case-insensitively)."),
                new("hotspots", "array<diagramHotspot>", true, "Non-empty list of hotspot annotations ({label, note, rect:[x,y,w,h]} if no masksPath). Coordinates are normalized 0..1 image fractions.")
            ],
            Example: new
            {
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
        if (!PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var p) || p is null)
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
        if (p.Hotspots.Count > PayloadRules.MaxHotspots)
            context.AddWarning("Lint.ExcessiveDiagramHotspots", block.Id, $"Diagram Explorer block has {p.Hotspots.Count} hotspots (recommended max {PayloadRules.MaxHotspots}).");
        var seenHotspots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            else if (!seenHotspots.Add(hs.Label.Trim()))
                context.AddWarning("Lint.DuplicateDiagramHotspot", block.Id, $"Diagram Explorer contains duplicate hotspot label '{hs.Label.Trim()}'.");
            if (string.IsNullOrWhiteSpace(hs.Note))
                context.AddError("Lint.EmptyDiagramHotspotNote", block.Id, $"Diagram hotspot #{i + 1} ('{hs.Label}') has an empty annotation note.");
            if (!PayloadRules.HasValidDiagramHotspotBounds(hs))
                context.AddError("Lint.InvalidDiagramHotspotBounds", block.Id, $"Diagram hotspot #{i + 1} ('{hs.Label}') has out-of-bounds rect [{string.Join(", ", hs.Rect ?? [])}]. Coordinates must stay in 0..1 with x+w<=1 and y+h<=1.");
        }
    }
}
