using Meloberry.Domain.ContentSpecs;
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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["classifyItem"] =
            [
                new("bucket", "string", false, "Target bucket name matching an entry in 'buckets' (required unless isDistractor is true)."),
                new("text", "string", false, "Sortable item chip Markdown/KaTeX text (text or imagePath required)."),
                new("imagePath", "string", false, "Optional image asset path for image classification."),
                new("isDistractor", "boolean", false, "Marks a decoy item that should remain unsorted (default false).")
            ]
        };
    public string AuthoringHint => "Provide 2..4 buckets[] (empty buckets allowed) and items [{bucket?, text?, imagePath?, isDistractor?}] with optional shuffleBank, title, and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "classify",
            CompactSignature: """
                // Quiz spec: classify (sort chips/images into 2-4 category buckets; empty buckets & distractors supported)
                { id?:string, topic:"classify", data:{ title?:string, buckets:string[], items:[{bucket?:string,text?:string,imagePath?:string,isDistractor?:bool}], shuffleBank?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Interactive multi-bucket classification / grouping drill supporting text/image chips, empty buckets, and distractors.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("classify"),
                new("title", "string", false, "Optional prompt/heading."),
                new("buckets", "array<string>", true, "2 to 4 bucket names (empty buckets allowed)."),
                new("items", "array<classifyItem>", true, "Items mapped via bucket name or marked isDistractor."),
                new("shuffleBank", "boolean", false, "Shuffle item pool on each WebApp opening (default true)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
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

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<ClassifyPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Classify question requires valid 'buckets' and 'items' payload data.", ErrorType.Validation);

        var buckets = (parsed.Buckets ?? [])
            .Where(b => b is not null)
            .Select((b, idx) => new ClassifyBucket(b.BucketId >= 0 ? b.BucketId : idx, b.Name?.Trim() ?? string.Empty))
            .ToList();
        var items = new List<ClassifyItem>();
        int itIdx = 0;
        foreach (var it in (parsed.Items ?? []).Where(x => x is not null))
        {
            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(it.ImagePath))
            {
                var imgCopy = await context.ResolveImageAsync(it.ImagePath, ct);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }
            items.Add(new ClassifyItem(
                itIdx++,
                it.IsDistractor ? null : it.BucketId,
                string.IsNullOrWhiteSpace(it.Text) ? null : it.Text.Trim(),
                storedImg,
                it.IsDistractor));
        }
        return PayloadCodec.Serialize(new ClassifyPayload(
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            buckets,
            items,
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            parsed.ShuffleBank));
    }

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<ClassifyPayload>(pq, "Classify", context, out var p)) return Task.CompletedTask;
        if (p.Buckets is null || p.Buckets.Count < 2)
        {
            context.AddError("Lint.InsufficientClassifyBuckets", pq.Id, $"Classify question has {p.Buckets?.Count ?? 0} bucket(s); at least 2 are required.");
            return Task.CompletedTask;
        }
        if (p.Buckets.Count > PayloadRules.MaxClassifyBuckets)
            context.AddWarning("Lint.ExcessiveClassifyBuckets", pq.Id, $"Classify question has {p.Buckets.Count} buckets (recommended max {PayloadRules.MaxClassifyBuckets}).");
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
        if (p.Items.Count > PayloadRules.MaxClassifyItems)
            context.AddWarning("Lint.ExcessiveClassifyItems", pq.Id, $"Classify question has {p.Items.Count} items (recommended max {PayloadRules.MaxClassifyItems}).");
        var seenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in p.Items)
        {
            if (it is null || (string.IsNullOrWhiteSpace(it.Text) && string.IsNullOrWhiteSpace(it.ImagePath)))
            {
                context.AddError("Lint.EmptyClassifyItem", pq.Id, "Classify question contains an item with neither text nor imagePath.");
                continue;
            }
            var dedupKey = $"{it.Text?.Trim() ?? string.Empty}|{it.ImagePath?.Trim() ?? string.Empty}";
            if (!seenItems.Add(dedupKey))
                context.AddError("Lint.DuplicateClassifyItem", pq.Id, $"Classify question contains duplicate item '{it.Text?.Trim() ?? it.ImagePath}'.");
            if (!it.IsDistractor && (!it.BucketId.HasValue || !bucketIds.Contains(it.BucketId.Value)))
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"Classify item '{it.Text ?? it.ImagePath}' references unknown bucketId {it.BucketId}.");
        }
        return Task.CompletedTask;
    }
}
