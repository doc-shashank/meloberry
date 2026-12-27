using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Reveal;

namespace Meloberry.Application.ContentSpecs.Specs.Reveal;

public sealed class RevealSpecModule : IContentSpecModule
{
    public static RevealSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => RevealSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("options", "Behavior", true,
        [
            new("showFirst", "Show first", "reveal-showFirst")
        ])
    ];
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["revealStep"] =
            [
                new("heading", "string", true, "Step cue/header text."),
                new("body", "string", true, "Step Markdown/KaTeX body revealed on click.")
            ]
        };
    public string AuthoringHint => "Provide ordered steps [{heading, body}] with optional title and showFirst.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "reveal",
            CompactSignature: """
                // Article spec: reveal (progressive step-through cards inside an article)
                { id?:string, topic:"reveal", data:{ title?:string, showFirst?:bool, steps:[{heading:string,body:string}] } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "Sequential progressive disclosure cards inside articles for active-recall pacing.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("reveal"),
                new("title", "string", false, "Optional header title."),
                new("showFirst", "boolean", false, "Reveal the first step immediately on load (default false)."),
                new("steps", "array<revealStep>", true, "Non-empty ordered list of {heading, body} steps.")
            ],
            Example: new
            {
                title = "Derive Ohm's Law",
                showFirst = false,
                steps = new[]
                {
                    new { heading = "Cue 1", body = "Current density is proportional to electric field." }
                }
            },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var p) || p is null)
        {
            context.AddError("Lint.InvalidRevealPayload", block.Id, "Reveal block has missing or invalid payload JSON.");
            return Task.CompletedTask;
        }
        if (p.Steps is null || p.Steps.Count == 0)
        {
            context.AddError("Lint.EmptyRevealSteps", block.Id, "Reveal block must define at least 1 step card.");
            return Task.CompletedTask;
        }
        if (p.Steps.Count > PayloadRules.MaxRevealSteps)
            context.AddWarning("Lint.ExcessiveRevealSteps", block.Id, $"Reveal block has {p.Steps.Count} steps (recommended max {PayloadRules.MaxRevealSteps}).");
        for (int i = 0; i < p.Steps.Count; i++)
        {
            var st = p.Steps[i];
            if (st is null || string.IsNullOrWhiteSpace(st.Heading) || string.IsNullOrWhiteSpace(st.Body))
                context.AddError("Lint.EmptyRevealStep", block.Id, $"Reveal step #{i + 1} must have both a non-empty heading and body.");
        }
        return Task.CompletedTask;
    }
}
