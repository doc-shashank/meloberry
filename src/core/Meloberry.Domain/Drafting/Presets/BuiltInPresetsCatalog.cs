using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Scaffolding;

namespace Meloberry.Domain.Drafting.Presets;

public static class BuiltInPresetsCatalog
{
    public static IReadOnlyList<WorkflowPreset> All { get; } = BuildCatalog();

    public static WorkflowPreset? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var trimmed = id.Trim();
        return All.FirstOrDefault(p => string.Equals(p.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsBuiltInId(string? id) => FindById(id) is not null;

    private static IReadOnlyList<WorkflowPreset> BuildCatalog()
    {
        return
        [
            // 3 Session presets
            CreatePreset(
                "session-standard-study",
                "Standard Study Session",
                "Balanced concept article with clinical callouts and tables followed by a mixed MCQ and flashcard practice quiz.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Core Concepts",
                    [
                        ("text", null), ("text", null),
                        ("callout", "clinical"),
                        ("table", "hideableCols")
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Concept Check",
                    [
                        ("mcq", "single"), ("mcq", "single"), ("mcq", "multi"),
                        ("flashcard", "text"), ("flashcard", "text")
                    ])
                ]),

            CreatePreset(
                "session-visual-clinical",
                "Visual & Clinical Deep-Dive",
                "Diagram-rich clinical module pairing interactive visual landmarks and hover notes with case vignettes and relabeling.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Anatomy & Mechanism",
                    [
                        ("text", null),
                        ("image", null),
                        ("diagram-explore", null),
                        ("callout", "pearl"),
                        ("link", null), ("link", null)
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Clinical Application",
                    [
                        ("case", null),
                        ("relabel", "reveal"),
                        ("mcq", "single"), ("mcq", "single"),
                        ("spot-error", "requireFix")
                    ])
                ]),

            CreatePreset(
                "session-rapid-revision",
                "Rapid High-Yield Revision",
                "Fast-paced summary with step-by-step reveals and comparison tables followed by high-yield recall drills.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "High-Yield Summary",
                    [
                        ("reveal", "showFirst"), ("reveal", "showFirst"),
                        ("table", "stickyFirstCol"),
                        ("callout", "warning")
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Rapid Recall Drill",
                    [
                        ("flashcard", "text"), ("flashcard", "text"), ("flashcard", "text"),
                        ("fill-blank", "fuzzy"), ("fill-blank", "fuzzy"),
                        ("match", null),
                        ("diff", "fill")
                    ])
                ]),

            // 3 Article-focused presets
            CreatePreset(
                "article-concept-guide",
                "Structured Concept Guide",
                "Focused study article combining narrative explanations, clinical callouts, comparison tables, and progressive reveals.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Concept Guide",
                    [
                        ("text", null), ("text", null),
                        ("callout", "pearl"), ("callout", "clinical"),
                        ("table", "hideableCols"),
                        ("reveal", "showFirst")
                    ])
                ]),

            CreatePreset(
                "article-visual-atlas",
                "Visual Atlas & Diagram Walkthrough",
                "Image-centric study article featuring figures, interactive diagram exploration, and hover definition cards.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Visual Atlas",
                    [
                        ("text", null),
                        ("image", null), ("image", null),
                        ("diagram-explore", null), ("diagram-explore", null),
                        ("link", null), ("link", null),
                        ("callout", "clinical")
                    ])
                ]),

            CreatePreset(
                "article-clinical-notes",
                "High-Yield Clinical Notes",
                "Concise bedside reference article with structured text, pearl/warning callouts, tables, and hover links.",
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Clinical Notes",
                    [
                        ("text", null), ("text", null),
                        ("callout", "clinical"), ("callout", "warning"),
                        ("table", "stickyFirstCol"),
                        ("link", null), ("link", null)
                    ])
                ]),

            // 3 Quiz-focused presets
            CreatePreset(
                "quiz-exam-drill",
                "Exam Practice Drill",
                "Board-style practice quiz mixing single/multi MCQs, assertion-reason, clinical case vignette, and numeric calculation.",
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Exam Practice Drill",
                    [
                        ("mcq", "single"), ("mcq", "single"), ("mcq", "single"), ("mcq", "multi"),
                        ("assertion-reason", "4opt"), ("assertion-reason", "4opt"),
                        ("case", null),
                        ("numeric", null)
                    ])
                ]),

            CreatePreset(
                "quiz-active-recall",
                "Active Recall & Flashcard Deck",
                "Memory-focused recall quiz combining flashcards, fill-in-the-blank prompts, matching, and classification.",
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Active Recall Deck",
                    [
                        ("flashcard", "text"), ("flashcard", "text"), ("flashcard", "text"), ("flashcard", "text"),
                        ("fill-blank", "fuzzy"), ("fill-blank", "fuzzy"),
                        ("match", null),
                        ("classify", null)
                    ])
                ]),

            CreatePreset(
                "quiz-mechanism-lab",
                "Mechanisms & Visual Lab Quiz",
                "Applied reasoning quiz featuring pathway ordering, differentiation tables, diagram relabeling, and error spotting.",
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Mechanisms & Lab",
                    [
                        ("mechanism", "parallel"), ("mechanism", "parallel"),
                        ("diff", "fill"), ("diff", "spot-wrong"),
                        ("relabel", "bank"),
                        ("spot-error", "requireFix")
                    ])
                ])
        ];
    }

    private static WorkflowPreset CreatePreset(
        string id,
        string name,
        string description,
        IReadOnlyList<BlueprintComponent> components)
    {
        return new WorkflowPreset(
            Id: id,
            Name: name,
            Description: description,
            Components: components,
            IsBuiltIn: true);
    }

    private static BlueprintComponent CreateComponent(
        string id,
        BlueprintComponentKind kind,
        string title,
        IReadOnlyList<(string Topic, string? Subtype)> specs)
    {
        var items = new List<BlueprintSpecInstance>(specs.Count);
        var perTopic = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < specs.Count; i++)
        {
            var (topic, subtype) = specs[i];
            int num = perTopic.GetValueOrDefault(topic, 0) + 1;
            perTopic[topic] = num;
            items.Add(new BlueprintSpecInstance($"{topic}_{i + 1}", topic, num, subtype));
        }
        return new BlueprintComponent(id, kind, title, items);
    }
}
