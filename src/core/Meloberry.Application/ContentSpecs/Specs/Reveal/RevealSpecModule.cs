using System.Text;
using System.Text.Json.Nodes;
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
    public string MarkdownHint => "Wrap in `:::reveal` ... `:::` and separate progressive cards with `> Step Title` lines.";
    public string MarkdownStarter => ":::reveal\n> Step 1: Trigger\nInitial physiological stimulus.\n\n> Step 2: Response\nDownstream compensatory mechanism.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "reveal",
            CompactSignature: """
                // Article block: reveal (progressive step-through / Socratic active-recall cards inside an article)
                { kind:"reveal", ref?:string, title?:string, showFirst?:bool, steps:[{heading:string,body:string}] }
                // Markdown: :::reveal{title?="..." showFirst?=false}\n> Step 1 Title\nStep 1 body\n> Step 2 Title\nStep 2 body\n:::
                """,
            Command: "Inside article.blocks[] or :::reveal{...} in Markdown",
            Summary: "Sequential progressive disclosure cards inside articles for active-recall pacing.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("reveal"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional header title."),
                new("showFirst", "boolean", false, "Reveal the first step immediately on load (default false)."),
                new("steps", "array<revealStep>", true, "Non-empty ordered list of {heading, body} steps.")
            ],
            Example: new
            {
                kind = "reveal",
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
        if (!Phase1PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var p) || p is null)
        {
            context.AddError("Lint.InvalidRevealPayload", block.Id, "Reveal block has missing or invalid payload JSON.");
            return Task.CompletedTask;
        }
        if (p.Steps is null || p.Steps.Count == 0)
        {
            context.AddError("Lint.EmptyRevealSteps", block.Id, "Reveal block must define at least 1 step card.");
            return Task.CompletedTask;
        }
        if (p.Steps.Count > Phase3PayloadRules.MaxRevealSteps)
            context.AddWarning("Lint.ExcessiveRevealSteps", block.Id, $"Reveal block has {p.Steps.Count} steps (recommended max {Phase3PayloadRules.MaxRevealSteps}).");
        for (int i = 0; i < p.Steps.Count; i++)
        {
            var st = p.Steps[i];
            if (st is null || string.IsNullOrWhiteSpace(st.Heading) || string.IsNullOrWhiteSpace(st.Body))
                context.AddError("Lint.EmptyRevealStep", block.Id, $"Reveal step #{i + 1} must have both a non-empty heading and body.");
        }
        return Task.CompletedTask;
    }

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "reveal" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        if (Phase1PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rev) && rev is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", rev.Title ?? block.CalloutTitle);
            obj["showFirst"] = rev.ShowFirst;
            var stepsArr = new JsonArray();
            foreach (var st in rev.Steps ?? [])
            {
                stepsArr.Add(new JsonObject
                {
                    ["heading"] = st.Heading,
                    ["body"] = st.Body
                });
            }
            obj["steps"] = stepsArr;
        }
        else
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", block.CalloutTitle);
            obj["showFirst"] = false;
            obj["steps"] = new JsonArray();
        }
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block)
    {
        var attrs = new List<string>();
        if (!string.IsNullOrWhiteSpace(block.RefKey)) attrs.Add($"ref=\"{block.RefKey}\"");
        Phase1PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rev);
        var title = rev?.Title ?? block.CalloutTitle;
        if (!string.IsNullOrWhiteSpace(title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(title)}\"");
        if (rev?.ShowFirst == true) attrs.Add("showFirst=true");

        var sb = new StringBuilder();
        sb.AppendLine(attrs.Count == 0 ? ":::reveal" : $":::reveal{{{string.Join(' ', attrs)}}}");
        foreach (var st in rev?.Steps ?? [])
        {
            sb.AppendLine($"> {st.Heading}");
            sb.AppendLine(st.Body);
        }
        sb.Append(":::");
        return sb.ToString();
    }
}
