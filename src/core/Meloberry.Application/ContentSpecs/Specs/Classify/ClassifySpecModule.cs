using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Classify;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Classify;

public sealed class ClassifySpecModule : IContentSpecModule
{
    public static ClassifySpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => ClassifySpecDescriptor.Instance;
    public string MarkdownHint => "Wrap in `:::classify` ... `:::` and group items under `[Bucket Name]` headings.";
    public string MarkdownStarter => ":::classify\n[Category A]\n- Item 1\n- Item 2\n[Category B]\n- Item 3\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "classify",
            CompactSignature: """
                // Question: classify (sort shuffled chips into 2-4 named category buckets)
                { type:"classify", ref?:string, title?:string, buckets:string[]|[{bucketId:int,name:string}], items:[{bucket:string|bucketId:int,text:string}], explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::classify{title?="..."}\n[Bucket A]\n- Item 1\n[Bucket B]\n- Item 2\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::classify{...} in Markdown",
            Summary: "Interactive multi-bucket classification / grouping drill with click-to-sort and drag-and-drop.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("classify"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional prompt/heading."),
                new("buckets", "array<string|bucket>", true, "2 to 4 bucket names or {bucketId, name} objects."),
                new("items", "array<classifyItem>", true, "Items mapped via bucket name or bucketId."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "classify",
                title = "Sort Diuretics",
                buckets = new[] { "Loop", "Thiazide" },
                items = new object[]
                {
                    new { bucket = "Loop", text = "Furosemide" },
                    new { bucket = "Thiazide", text = "Hydrochlorothiazide" }
                }
            },
            Scope: "content",
            Category: "question");

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<ClassifyPayload>(pq, "Classify", context, out var p)) return Task.CompletedTask;
        if (p.Buckets is null || p.Buckets.Count < 2)
        {
            context.AddError("Lint.InsufficientClassifyBuckets", pq.Id, $"Classify question has {p.Buckets?.Count ?? 0} bucket(s); at least 2 are required.");
            return Task.CompletedTask;
        }
        if (p.Buckets.Count > Phase3PayloadRules.MaxClassifyBuckets)
            context.AddWarning("Lint.ExcessiveClassifyBuckets", pq.Id, $"Classify question has {p.Buckets.Count} buckets (recommended max {Phase3PayloadRules.MaxClassifyBuckets}).");
        var bucketIds = new HashSet<int>();
        var bucketNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in p.Buckets)
        {
            if (b is null || string.IsNullOrWhiteSpace(b.Name))
            {
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Classify bucket name cannot be empty.");
                continue;
            }
            if (!bucketIds.Add(b.BucketId))
                context.AddError("Lint.DuplicateClassifyBucket", pq.Id, $"Duplicate classify bucketId {b.BucketId}.");
            if (!bucketNames.Add(b.Name.Trim()))
                context.AddError("Lint.DuplicateClassifyBucket", pq.Id, $"Duplicate bucket name '{b.Name.Trim()}'.");
        }
        if (p.Items is null || p.Items.Count == 0)
        {
            context.AddError("Lint.EmptyClassifyBucket", pq.Id, "Classify question must contain items assigned to its buckets.");
            return Task.CompletedTask;
        }
        if (p.Items.Count > Phase3PayloadRules.MaxClassifyItems)
            context.AddWarning("Lint.ExcessiveClassifyItems", pq.Id, $"Classify question has {p.Items.Count} items (recommended max {Phase3PayloadRules.MaxClassifyItems}).");
        var itemCounts = bucketIds.ToDictionary(id => id, _ => 0);
        var seenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in p.Items)
        {
            if (it is null || string.IsNullOrWhiteSpace(it.Text))
            {
                context.AddError("Lint.EmptyClassifyItem", pq.Id, "Classify question contains an item with empty text.");
                continue;
            }
            if (!seenItems.Add(it.Text.Trim()))
                context.AddError("Lint.DuplicateClassifyItem", pq.Id, $"Classify question contains duplicate item '{it.Text.Trim()}'.");
            if (!bucketIds.Contains(it.BucketId))
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"Classify item '{it.Text}' references unknown bucketId {it.BucketId}.");
            else
                itemCounts[it.BucketId]++;
        }
        foreach (var b in p.Buckets)
        {
            if (b is not null && itemCounts.TryGetValue(b.BucketId, out int cnt) && cnt == 0)
                context.AddError("Lint.EmptyClassifyBucket", pq.Id, $"Classify bucket '{b.Name}' has 0 items assigned.");
        }
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<ClassifyPayload>(question.PayloadJson, out var cls) && cls is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", cls.Title);
            var bucketsArr = new JsonArray();
            foreach (var b in cls.Buckets ?? [])
            {
                bucketsArr.Add(new JsonObject
                {
                    ["bucketId"] = b.BucketId,
                    ["name"] = b.Name
                });
            }
            obj["buckets"] = bucketsArr;
            var itemsArr = new JsonArray();
            foreach (var it in cls.Items ?? [])
            {
                itemsArr.Add(new JsonObject
                {
                    ["bucketId"] = it.BucketId,
                    ["text"] = it.Text
                });
            }
            obj["items"] = itemsArr;
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", cls.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<ClassifyPayload>(question.PayloadJson, out var cls);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (!string.IsNullOrWhiteSpace(cls?.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(cls.Title)}\"");
        sb.AppendLine(attrs.Count == 0 ? $"{fence}classify" : $"{fence}classify{{{string.Join(' ', attrs)}}}");
        foreach (var b in cls?.Buckets ?? [])
        {
            sb.AppendLine($"[{b.Name}]");
            foreach (var it in (cls?.Items ?? []).Where(x => x.BucketId == b.BucketId))
                sb.AppendLine($"- {it.Text}");
        }
        SpecModuleHelpers.AppendExplanationAndLayout(sb, cls?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "buckets", "items", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<ClassifyPayload>(pq.PayloadJson, out var current) || current is null)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Existing classify question has corrupted payload JSON.", ErrorType.Validation));

        var title = current.Title;
        var buckets = current.Buckets ?? [];
        var items = current.Items ?? [];
        var explanation = current.Explanation;

        if (SpecPatchHelpers.TryReadNullableString(patch, "title", out var tVal, out var tErr)) title = tVal;
        else if (tErr is not null) return Task.FromResult<Result>(tErr);
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return Task.FromResult<Result>(expErr);
        if (SpecPatchHelpers.TryGetProp(patch, "buckets", out var bN))
        {
            if (bN is not JsonArray bArr || bArr.Count < 2)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'buckets' must be an array with at least 2 buckets.", ErrorType.Validation, Path: "buckets"));
            var parsedB = new List<ClassifyBucket>(bArr.Count);
            var seenBucketIds = new HashSet<int>();
            for (int i = 0; i < bArr.Count; i++)
            {
                var el = bArr[i];
                if (el is JsonValue sv && sv.GetValueKind() == JsonValueKind.String)
                {
                    var bucketName = sv.GetValue<string>().Trim();
                    if (string.IsNullOrWhiteSpace(bucketName))
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify bucket at index {i} cannot be empty.", ErrorType.Validation, Path: "buckets"));
                    if (!seenBucketIds.Add(i))
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Duplicate classify bucketId {i} at index {i}.", ErrorType.Validation, Path: "buckets"));
                    parsedB.Add(new ClassifyBucket(i, bucketName));
                }
                else if (el is JsonObject bo && SpecPatchHelpers.TryReadRequiredString(bo, "name", out var bucketObjName, out _, trim: true))
                {
                    int bid = SpecPatchHelpers.TryGetProp(bo, "bucketId", out var bi) && bi is JsonValue biv && biv.TryGetValue<int>(out var bIdVal) ? bIdVal : i;
                    if (!seenBucketIds.Add(bid))
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Duplicate classify bucketId {bid} at index {i}.", ErrorType.Validation, Path: "buckets"));
                    parsedB.Add(new ClassifyBucket(bid, bucketObjName));
                }
                else return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify bucket at index {i} must be a non-empty string or {{bucketId, name}} with non-empty 'name'.", ErrorType.Validation, Path: "buckets"));
            }
            buckets = parsedB;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "items", out var itN))
        {
            if (itN is not JsonArray itArr || itArr.Count == 0)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'items' must be a non-empty array.", ErrorType.Validation, Path: "items"));
            var validBucketIds = buckets.Select(b => b.BucketId).ToHashSet();
            var parsedItems = new List<ClassifyItem>(itArr.Count);
            for (int i = 0; i < itArr.Count; i++)
            {
                if (itArr[i] is not JsonObject io || !SpecPatchHelpers.TryReadRequiredString(io, "text", out var itemText, out _, trim: true))
                    return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify item at index {i} must have non-empty 'text'.", ErrorType.Validation, Path: "items"));
                int bid;
                if (SpecPatchHelpers.TryGetProp(io, "bucketId", out var biN) && biN is JsonValue biv && biv.TryGetValue<int>(out var bidVal))
                {
                    if (!validBucketIds.Contains(bidVal))
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify item at index {i} references unknown bucketId {bidVal}.", ErrorType.Validation, Path: "items"));
                    bid = bidVal;
                }
                else if (SpecPatchHelpers.TryGetProp(io, "bucket", out var bNameN))
                {
                    if (bNameN is null || bNameN.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(bNameN.GetValue<string>()))
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify item at index {i} 'bucket' must be a non-empty string.", ErrorType.Validation, Path: "items"));
                    var matchedBucket = buckets.FirstOrDefault(b => string.Equals(b.Name, bNameN.GetValue<string>().Trim(), StringComparison.OrdinalIgnoreCase));
                    if (matchedBucket is null)
                        return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify item at index {i} references unknown bucket '{bNameN.GetValue<string>().Trim()}'.", ErrorType.Validation, Path: "items"));
                    bid = matchedBucket.BucketId;
                }
                else
                {
                    return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Classify item at index {i} must specify 'bucket' or 'bucketId'.", ErrorType.Validation, Path: "items"));
                }
                parsedItems.Add(new ClassifyItem(i, bid, itemText));
            }
            items = parsedItems;
        }
        else
        {
            var validBucketIds = buckets.Select(b => b.BucketId).ToHashSet();
            if (items.Any(it => !validBucketIds.Contains(it.BucketId)))
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Updated 'buckets' orphans one or more existing classify items; update 'items' as well.", ErrorType.Validation, Path: "buckets"));
        }

        return Task.FromResult(pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new ClassifyPayload(title, buckets, items, explanation))));
    }
}
