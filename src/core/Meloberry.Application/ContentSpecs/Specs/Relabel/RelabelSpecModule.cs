using Meloberry.Domain.ContentSpecs;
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
    public bool AllowsTopLevelQuestionImagePath => true;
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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["relabelBox"] =
            [
                new("label", "string", true, "Primary canonical label text."),
                new("aliases", "array<string>", false, "Optional additional accepted answers in recall mode."),
                new("rect", "array<number>", false, "Normalized [x, y, w, h] coordinates in 0..1 (required unless 'rects' is provided)."),
                new("rects", "array<array<number>>", false, "Optional list of linked normalized [x, y, w, h] rects sharing one external badge and quiz slot.")
            ]
        };
    public string AuthoringHint => "Provide imagePath + mode/style and either masksPath (.meta.json, with optional include strings or {label?, masks:[...]} groups) or inline boxes [{label, aliases?, rect|rects}].";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "relabel",
            CompactSignature: """
                // Quiz spec: relabel (single unmasked image + normalized [0..1] overlay boxes via inline rect/rects or mby pdf .meta.json)
                { id?:string, topic:"relabel", data:{ imagePath:string, prompt?:string, mode?:"reveal"|"bank"|"recall", style?:"solid"|"blur"|"pixelate"|"whiteout", masksPath?:string, include?:(string|{label?:string,masks:string[]})[], boxes?:[{label:string,aliases?:string[],rect?:[x,y,w,h],rects?:[[x,y,w,h],...]}], distractors?:string[], fuzzy?:bool, caseSensitive?:bool, uniformMaskWidth?:bool, shuffleBank?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Interactive image-occlusion and diagram relabeling with reveal (4-tier SRS), word-bank, and typed recall modes over one unmasked image.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("relabel"),
                new("imagePath", "string", true, "Relative path to the single unmasked diagram image."),
                new("prompt", "string", false, "Optional prompt/instruction Markdown/KaTeX."),
                new("mode", "string", false, "Interaction mode (default 'bank').", ["reveal", "bank", "recall"]),
                new("style", "string", false, "Occlusion box style (default 'solid').", ["solid", "blur", "pixelate", "whiteout"]),
                new("masksPath", "string", false, "Optional sidecar (mby pdf extract .meta.json). Mutually exclusive with inline 'boxes'."),
                new("include", "array<string>", false, "Optional label filter or linked mask groups applied to sidecar boxes (string or {label?:string, masks:string[]})."),
                new("boxes", "array<relabelBox>", false, "Inline boxes with normalized 0..1 image-fraction coordinates ({label, aliases?, rect:[x,y,w,h] | rects:[[...], ...]}). Mutually exclusive with masksPath."),
                new("distractors", "array<string>", false, "Optional decoy labels added to the bank in 'bank' mode."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 in 'recall' mode (default true)."),
                new("caseSensitive", "boolean", false, "Require exact case match in 'recall' mode (default false)."),
                new("uniformMaskWidth", "boolean", false, "Normalize mask box widths (clamped to avoid overlapping unmasked text) so box size doesn't give away the answer (default false)."),
                new("shuffleBank", "boolean", false, "Shuffle label bank on each WebApp opening (default true)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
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

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Relabel question requires 'imagePath' and either 'masksPath' or 'boxes'.", ErrorType.Validation);

        var rawImagePath = parsed.ImagePath ?? string.Empty;
        var rawBoxes = parsed.Boxes ?? [];

        if (!string.IsNullOrWhiteSpace(parsed.MasksPath) && rawBoxes.Count > 0)
            return new Error("Json.InvalidQuestion", "Specify either 'masksPath' sidecar or inline 'boxes', not both.", ErrorType.Validation);

        string storedImagePath = string.Empty;
        if (!string.IsNullOrWhiteSpace(rawImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(rawImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImagePath = imgCopy.Value ?? string.Empty;
        }

        IReadOnlyList<RelabelBox> resolvedBoxes;
        IReadOnlyList<IReadOnlyList<double>>? avoidRects = parsed.AvoidRects;
        if (!string.IsNullOrWhiteSpace(parsed.MasksPath))
        {
            var sidecarRes = SpecMaterializer.ResolveConfinedSidecarFile(
                parsed.MasksPath,
                context.ComponentAssetDirectory,
                context.SidecarFileReader,
                context.SpecRootDirectory,
                specLabel: "Relabel",
                errorPrefix: "Relabel");
            if (!sidecarRes.IsSuccess) return sidecarRes.Error!;
            var boxesRes = await SpecMaterializer.LoadRelabelSidecarWithAvoidAsync(
                sidecarRes.Value,
                parsed.MasksPath,
                parsed.Include,
                context.SidecarFileReader,
                ct);
            if (!boxesRes.IsSuccess) return boxesRes.Error!;
            resolvedBoxes = boxesRes.Value.Boxes;
            avoidRects = boxesRes.Value.AvoidRects;
        }
        else
        {
            var normalizedBoxes = new List<RelabelBox>(rawBoxes.Count);
            for (int idx = 0; idx < rawBoxes.Count; idx++)
            {
                var b = rawBoxes[idx];
                if (b is null)
                    return new Error("Json.InvalidQuestion", $"Relabel box at index {idx} cannot be null.", ErrorType.Validation);
                var aliases = (b.Aliases ?? [])
                    .Where(a => !string.IsNullOrWhiteSpace(a))
                    .Select(a => a.Trim())
                    .ToList();
                var normRects = SpecMaterializer.NormalizeMultiRects(b.Rect, b.Rects, out var primaryRect);
                normalizedBoxes.Add(new RelabelBox(idx + 1, b.Label?.Trim() ?? string.Empty, aliases, primaryRect, normRects));
            }
            resolvedBoxes = normalizedBoxes;
        }

        var mode = string.IsNullOrWhiteSpace(parsed.Mode) ? "bank" : PayloadRules.NormalizeRelabelMode(parsed.Mode);
        var style = string.IsNullOrWhiteSpace(parsed.Style) ? "solid" : PayloadRules.NormalizeRelabelStyle(parsed.Style);
        var distractors = (parsed.Distractors ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim())
            .ToList();

        return PayloadCodec.Serialize(new RelabelImagePayload(
            storedImagePath,
            string.IsNullOrWhiteSpace(parsed.Prompt) ? null : parsed.Prompt.Trim(),
            mode,
            style,
            resolvedBoxes,
            distractors,
            parsed.Fuzzy,
            parsed.CaseSensitive,
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            MasksPath: null,
            Include: null,
            AvoidRects: avoidRects,
            UniformMaskWidth: parsed.UniformMaskWidth,
            ShuffleBank: parsed.ShuffleBank));
    }

    public async Task<string?> ResolveInMemoryQuestionPayloadAsync(SpecInMemoryPayloadContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(context.PayloadJson, out var parsedRel) ||
            parsedRel is null)
        {
            return context.PayloadJson;
        }

        if (string.IsNullOrWhiteSpace(parsedRel.MasksPath))
        {
            if (parsedRel.Boxes is { Count: > 0 } &&
                parsedRel.Boxes.Any(b => b is not null && b.Rects is { Count: > 0 } && (b.Rect is null || b.Rect.Count != 4)))
            {
                var normalizedBoxes = parsedRel.Boxes
                    .Where(b => b is not null)
                    .Select((b, idx) =>
                    {
                        var normRects = SpecMaterializer.NormalizeMultiRects(b.Rect, b.Rects, out var primaryRect);
                        return b with { Index = idx + 1, Rect = primaryRect, Rects = normRects };
                    })
                    .ToList();
                return PayloadCodec.Serialize(parsedRel with { Boxes = normalizedBoxes });
            }
            return context.PayloadJson;
        }

        if (!PathConfinement.TryResolveInside(context.WorkspaceDirectory, parsedRel.MasksPath, out var sidecarFull) ||
            !context.SidecarFileReader.FileExists(sidecarFull))
        {
            context.Issues.Add(new SpecMaterializationIssue(context.ComponentId, context.SpecId, "Draft.AssetNotFound",
                $"Referenced masks sidecar '{parsedRel.MasksPath}' was not found.",
                "Extract or copy the .meta.json file into ./assets/."));
            return null;
        }

        var boxesRes = await SpecMaterializer.LoadRelabelSidecarWithAvoidAsync(
            sidecarFull, parsedRel.MasksPath, parsedRel.Include, context.SidecarFileReader, ct);
        if (!boxesRes.IsSuccess)
        {
            context.Issues.Add(new SpecMaterializationIssue(
                context.ComponentId, context.SpecId, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
            return null;
        }

        var imgPath = !string.IsNullOrWhiteSpace(parsedRel.ImagePath) ? parsedRel.ImagePath : (context.FallbackImagePath ?? string.Empty);
        return PayloadCodec.Serialize(parsedRel with
        {
            ImagePath = imgPath,
            Boxes = boxesRes.Value.Boxes,
            MasksPath = null,
            Include = null,
            AvoidRects = boxesRes.Value.AvoidRects
        });
    }

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<RelabelImagePayload>(pq, "Relabel", context, out var p)) return;
        await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
        if (!PayloadRules.IsValidRelabelMode(p.Mode))
            context.AddError("Lint.InvalidRelabelMode", pq.Id, $"Invalid relabel mode '{p.Mode}'. Supported modes: 'reveal', 'bank', 'recall'.");
        if (!PayloadRules.IsValidRelabelStyle(p.Style))
            context.AddError("Lint.InvalidRelabelStyle", pq.Id, $"Invalid relabel style '{p.Style}'. Supported styles: 'solid', 'blur', 'pixelate', 'whiteout'.");
        if (p.Boxes is null || p.Boxes.Count == 0)
        {
            context.AddError("Lint.EmptyRelabelBoxes", pq.Id, "Relabel question must define at least 1 overlay box.");
            return;
        }
        var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            else if (!seenLabels.Add(box.Label.Trim()))
                context.AddWarning("Lint.DuplicateRelabelBox", pq.Id, $"Relabel question contains duplicate box label '{box.Label.Trim()}'.");
            if (!PayloadRules.HasValidRelabelBoxBounds(box))
                context.AddError("Lint.InvalidRelabelBoxBounds", pq.Id, $"Relabel box #{i + 1} ('{box.Label}') has out-of-bounds rect [{string.Join(", ", box.Rect ?? [])}]. Coordinates must stay within 0..1 with x+w<=1 and y+h<=1.");
        }
    }
}
