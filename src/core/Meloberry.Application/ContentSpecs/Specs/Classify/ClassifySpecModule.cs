using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Classify;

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
                new("bucket", "string", true, "Target bucket name matching an entry in 'buckets'."),
                new("text", "string", true, "Sortable item chip Markdown/KaTeX text.")
            ]
        };
    public string AuthoringHint => "Provide 2..4 buckets[] and items [{bucket, text}] with optional title and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "classify",
            CompactSignature: """
                // Quiz spec: classify (sort shuffled chips into 2-4 named category buckets)
                { id?:string, topic:"classify", data:{ title?:string, buckets:string[], items:[{bucket:string,text:string}], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Interactive multi-bucket classification / grouping drill with click-to-sort and drag-and-drop.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("classify"),
                new("title", "string", false, "Optional prompt/heading."),
                new("buckets", "array<string>", true, "2 to 4 bucket names."),
                new("items", "array<classifyItem>", true, "Items mapped via bucket name."),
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
}
