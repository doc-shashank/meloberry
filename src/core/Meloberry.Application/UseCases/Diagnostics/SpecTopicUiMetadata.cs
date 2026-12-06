namespace Meloberry.Application.UseCases.Diagnostics;

internal static class SpecTopicUiMetadata
{
    private sealed record TopicUiEntry(
        bool SupportsImage,
        IReadOnlyList<SchemaModeGroupSpec> ModeGroups,
        string MarkdownHint,
        string MarkdownStarter);

    private static readonly Dictionary<string, TopicUiEntry> Entries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = new(
            false,
            [],
            "Standard Markdown + KaTeX ($inline$ or $$block$$). No outer fence needed.",
            "## Heading\n\nExplain the core concept clearly here."),
        ["image"] = new(
            true,
            [],
            "Pick a workspace image or extract from PDF. Use `![alt](assets/file.png \"caption\")`.",
            "![Diagram alt text](assets/placeholder.png \"Optional caption\")"),
        ["callout"] = new(
            false,
            [
                new("tone", "Tone", true,
                [
                    new("pearl", "Pearl", "callout-pearl"),
                    new("clinical", "Clinical", "callout-clinical"),
                    new("warning", "Warning", "callout-warning")
                ])
            ],
            "Wrap in `:::callout{tone=\"pearl|clinical|warning\"}` ... `:::`.",
            ":::callout{tone=\"pearl\"}\n**Key takeaway:** Highlight the clinical pearl or pitfall here.\n:::"),
        ["table"] = new(
            false,
            [
                new("options", "Table", true,
                [
                    new("hideableCols", "Hideable cols", "table-hideableCols"),
                    new("stickyFirstCol", "Sticky 1st col", "table-stickyFirstCol")
                ])
            ],
            "Wrap a Markdown pipe table in `:::table` ... `:::` (optional `hideableCols=\"2\"` / `stickyFirstCol=true`).",
            ":::table\n| Feature | Entity A | Entity B |\n| --- | --- | --- |\n| Mechanism | Value A | Value B |\n:::"),
        ["diagram-explore"] = new(
            true,
            [],
            "Wrap in `:::diagram-explore{image=\"assets/fig.png\"}` with `boxes:` YAML (or `masks=\"assets/fig.masks.json\"` + `- Label: Explanation`).",
            ":::diagram-explore{image=\"assets/placeholder.png\"}\nboxes:\n  - label: \"Structure A\"\n    rect: [0.15, 0.2, 0.25, 0.1]\n    note: \"Describe this structure.\"\n:::"),
        ["reveal"] = new(
            false,
            [
                new("options", "Behavior", true,
                [
                    new("showFirst", "Show first", "reveal-showFirst")
                ])
            ],
            "Wrap in `:::reveal` ... `:::` and separate progressive cards with `> Step Title` lines.",
            ":::reveal\n> Step 1: Trigger\nInitial physiological stimulus.\n\n> Step 2: Response\nDownstream compensatory mechanism.\n:::"),
        ["link"] = new(
            true,
            [],
            "Wrap in `:::link{id=\"card-1\" title=\"Title\"}` ... `:::`; reference via `[text](mby://card/card-1)`.",
            ":::link{id=\"card-1\" title=\"Reference\"}\nConcise definition or clinical note shown on hover.\n:::"),
        ["mcq"] = new(
            true,
            [
                new("variant", "Selection", false,
                [
                    new("single", "Single", "mcq"),
                    new("multi", "Multi-correct", "mcq-multi"),
                    new("mixed", "Mixed", "mcq-mixed")
                ])
            ],
            "Wrap in `:::mcq` (add `{multi=true}` for multi-correct) ... `:::`. Use `- [x]`/`- [ ]` options and `:::explanation` (never `> Explanation`); close once with `:::`.",
            ":::mcq\nWhich mechanism best explains this finding?\n- [x] Correct option\n- [ ] Distractor A\n- [ ] Distractor B\n- [ ] Distractor C\n:::explanation\nBrief rationale.\n:::"),
        ["flashcard"] = new(
            true,
            [
                new("variant", "Style", false,
                [
                    new("text", "Text", "flashcard-text"),
                    new("diagram", "Diagram/Masked", "flashcard-diagram"),
                    new("mixed", "Mixed", "flashcard-mixed")
                ])
            ],
            "Wrap in `:::flashcard` ... `:::` with `:::front` and `:::back` inline dividers (single closing `:::`).",
            ":::flashcard\n:::front\nPrompt or structure to recall\n:::back\nConcise high-yield answer\n:::"),
        ["fill-blank"] = new(
            false,
            [
                new("matching", "Matching", true,
                [
                    new("fuzzy", "Fuzzy", "fill-blank-fuzzy"),
                    new("caseSensitive", "Case-sensitive", "fill-blank-caseSensitive")
                ])
            ],
            "Wrap in `:::fill-blank` ... `:::` and mark answers with `{{primary | alias}}`.",
            ":::fill-blank\nDepolarization is driven by rapid influx of {{sodium | Na+}} ions.\n:::"),
        ["assertion-reason"] = new(
            false,
            [
                new("scheme", "Scheme", false,
                [
                    new("4opt", "4-opt", "assertion-reason-4opt"),
                    new("5opt", "5-opt", "assertion-reason-5opt")
                ]),
                new("options", "Extra", true,
                [
                    new("both-false", "Include both-false", "assertion-reason-both-false")
                ])
            ],
            "Wrap in `:::assertion-reason{answer=\"both-explain\"}` ... `:::` with `A:` and `R:` lines.",
            ":::assertion-reason{answer=\"both-explain\"}\nA: Assertion statement.\nR: Reason explaining the assertion.\n:::"),
        ["spot-error"] = new(
            true,
            [
                new("options", "Behavior", true,
                [
                    new("requireFix", "Require fix", "spot-error-requireFix"),
                    new("allowNoError", "Allow no-error", "spot-error-allowNoError")
                ])
            ],
            "Wrap in `:::spot-error` ... `:::` with >=2 spans (`[valid span]` and `[~~wrong~~ -> correction]`).",
            ":::spot-error\nThe [left ventricle] pumps blood into the [~~pulmonary artery~~ -> aorta].\n:::"),
        ["diff"] = new(
            false,
            [
                new("mode", "Mode", false,
                [
                    new("fill", "Fill", "diff-fill"),
                    new("spot-wrong", "Spot wrong", "diff-spot-wrong"),
                    new("rearrange", "Rearrange", "diff-rearrange")
                ]),
                new("options", "Extra", true,
                [
                    new("bank", "Word bank", "diff-bank")
                ])
            ],
            "Wrap in `:::diff{mode=\"fill|spot-wrong|rearrange\"}` ... `:::` around a Markdown pipe table.",
            ":::diff{mode=\"fill\"}\n| Property | Type A | Type B |\n| --- | --- | --- |\n| Onset | {{Acute}} | {{Chronic}} |\n:::"),
        ["mechanism"] = new(
            false,
            [
                new("features", "Structure", true,
                [
                    new("parallel", "Parallel steps", "mechanism-parallel"),
                    new("distractors", "Distractors", "mechanism-distractors")
                ])
            ],
            "Wrap in `:::mechanism` ... `:::` with numbered steps (`1.`, `2.`); repeat numbers for parallel steps.",
            ":::mechanism\n1. Initial trigger\n2. Intermediate cascade\n3. Final physiological effect\n:::"),
        ["relabel"] = new(
            true,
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
            ],
            "Wrap in `:::relabel{image=\"assets/fig.png\" mode=\"bank\" style=\"blur\"}` ... `:::` with `prompt:` and `boxes:` (or `masks=\"assets/fig.masks.json\"`).",
            ":::relabel{image=\"assets/placeholder.png\" mode=\"bank\" style=\"blur\"}\nprompt: Identify the labeled structures.\nboxes:\n  - label: \"Structure A\"\n    rect: [0.15, 0.2, 0.25, 0.1]\n:::"),
        ["case"] = new(
            true,
            [],
            "Wrap in `:::case` ... `:::` with vignette stem and 4-colon nested `::::mcq` or `::::numeric` sub-questions.",
            ":::case\nA 55-year-old patient presents with...\n::::mcq\nWhat is the most likely diagnosis?\n- [x] Diagnosis A\n- [ ] Diagnosis B\n::::\n:::"),
        ["classify"] = new(
            false,
            [],
            "Wrap in `:::classify` ... `:::` and group items under `[Bucket Name]` headings.",
            ":::classify\n[Category A]\n- Item 1\n- Item 2\n[Category B]\n- Item 3\n:::"),
        ["match"] = new(
            false,
            [],
            "Wrap in `:::match` ... `:::` with `- Left :: Right` pairs.",
            ":::match\n- Receptor A :: Mechanism 1\n- Receptor B :: Mechanism 2\n:::"),
        ["numeric"] = new(
            true,
            [],
            "Wrap in `:::numeric{answer=42 tolerance=\"5%\" unit=\"mL\"}` ... `:::`.",
            ":::numeric{answer=42 tolerance=\"5%\" unit=\"units\"}\nCalculate the expected value.\n:::")
    };

    public static SchemaTopicDefinition Enrich(SchemaTopicDefinition def, bool includeTemplates)
    {
        if (!Entries.TryGetValue(def.Topic, out var entry))
            return def;

        return def with
        {
            ModeGroups = entry.ModeGroups,
            SupportsImage = entry.SupportsImage,
            MarkdownHint = includeTemplates ? entry.MarkdownHint : null,
            MarkdownStarter = includeTemplates ? entry.MarkdownStarter : null
        };
    }
}
