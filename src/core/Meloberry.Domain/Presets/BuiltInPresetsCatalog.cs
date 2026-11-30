using Meloberry.Domain.Scaffolding;

namespace Meloberry.Domain.Presets;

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
                BlueprintContainerKind.Session,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Core Concepts",
                    [
                        new BlueprintSelection("text", true, 2),
                        new BlueprintSelection("callout", true, 1, Modes: ["clinical"]),
                        new BlueprintSelection("table", true, 1, Modes: ["hideableCols"])
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Concept Check",
                    [
                        new BlueprintSelection("mcq", true, 3, ModeCounts: new Dictionary<string, int> { ["single"] = 2, ["multi"] = 1 }),
                        new BlueprintSelection("flashcard", true, 2, Modes: ["text"])
                    ])
                ]),

            CreatePreset(
                "session-visual-clinical",
                "Visual & Clinical Deep-Dive",
                "Diagram-rich clinical module pairing interactive visual landmarks and hover notes with case vignettes and relabeling.",
                BlueprintContainerKind.Session,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Anatomy & Mechanism",
                    [
                        new BlueprintSelection("text", true, 1),
                        new BlueprintSelection("image", true, 1),
                        new BlueprintSelection("diagram-explore", true, 1),
                        new BlueprintSelection("callout", true, 1, Modes: ["pearl"]),
                        new BlueprintSelection("link", true, 2)
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Clinical Application",
                    [
                        new BlueprintSelection("case", true, 1),
                        new BlueprintSelection("relabel", true, 1, Modes: ["reveal"]),
                        new BlueprintSelection("mcq", true, 2, Modes: ["single"]),
                        new BlueprintSelection("spot-error", true, 1, Modes: ["requireFix"])
                    ])
                ]),

            CreatePreset(
                "session-rapid-revision",
                "Rapid High-Yield Revision",
                "Fast-paced summary with step-by-step reveals and comparison tables followed by high-yield recall drills.",
                BlueprintContainerKind.Session,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "High-Yield Summary",
                    [
                        new BlueprintSelection("reveal", true, 2, Modes: ["showFirst"]),
                        new BlueprintSelection("table", true, 1, Modes: ["stickyFirstCol"]),
                        new BlueprintSelection("callout", true, 1, Modes: ["warning"])
                    ]),
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Rapid Recall Drill",
                    [
                        new BlueprintSelection("flashcard", true, 3, Modes: ["text"]),
                        new BlueprintSelection("fill-blank", true, 2, Modes: ["fuzzy"]),
                        new BlueprintSelection("match", true, 1),
                        new BlueprintSelection("diff", true, 1, Modes: ["fill"])
                    ])
                ]),

            // 3 Standalone Article presets
            CreatePreset(
                "article-concept-guide",
                "Structured Concept Guide",
                "Standalone article combining narrative explanations, clinical callouts, comparison tables, and progressive reveals.",
                BlueprintContainerKind.StandaloneArticle,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Concept Guide",
                    [
                        new BlueprintSelection("text", true, 2),
                        new BlueprintSelection("callout", true, 2, ModeCounts: new Dictionary<string, int> { ["pearl"] = 1, ["clinical"] = 1 }),
                        new BlueprintSelection("table", true, 1, Modes: ["hideableCols"]),
                        new BlueprintSelection("reveal", true, 1, Modes: ["showFirst"])
                    ])
                ]),

            CreatePreset(
                "article-visual-atlas",
                "Visual Atlas & Diagram Walkthrough",
                "Image-centric standalone article featuring figures, interactive diagram exploration, and hover definition cards.",
                BlueprintContainerKind.StandaloneArticle,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Visual Atlas",
                    [
                        new BlueprintSelection("text", true, 1),
                        new BlueprintSelection("image", true, 2),
                        new BlueprintSelection("diagram-explore", true, 2),
                        new BlueprintSelection("link", true, 2),
                        new BlueprintSelection("callout", true, 1, Modes: ["clinical"])
                    ])
                ]),

            CreatePreset(
                "article-clinical-notes",
                "High-Yield Clinical Notes",
                "Concise bedside reference article with structured text, pearl/warning callouts, tables, and hover links.",
                BlueprintContainerKind.StandaloneArticle,
                [
                    CreateComponent("a1", BlueprintComponentKind.Article, "Clinical Notes",
                    [
                        new BlueprintSelection("text", true, 2),
                        new BlueprintSelection("callout", true, 2, ModeCounts: new Dictionary<string, int> { ["clinical"] = 1, ["warning"] = 1 }),
                        new BlueprintSelection("table", true, 1, Modes: ["stickyFirstCol"]),
                        new BlueprintSelection("link", true, 2)
                    ])
                ]),

            // 3 Standalone Quiz presets
            CreatePreset(
                "quiz-exam-drill",
                "Exam Practice Drill",
                "Board-style standalone quiz mixing single/multi MCQs, assertion-reason, clinical case vignette, and numeric calculation.",
                BlueprintContainerKind.StandaloneQuiz,
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Exam Practice Drill",
                    [
                        new BlueprintSelection("mcq", true, 4, ModeCounts: new Dictionary<string, int> { ["single"] = 3, ["multi"] = 1 }),
                        new BlueprintSelection("assertion-reason", true, 2, Modes: ["4opt"]),
                        new BlueprintSelection("case", true, 1),
                        new BlueprintSelection("numeric", true, 1)
                    ])
                ]),

            CreatePreset(
                "quiz-active-recall",
                "Active Recall & Flashcard Deck",
                "Memory-focused standalone quiz combining flashcards, fill-in-the-blank prompts, matching, and classification.",
                BlueprintContainerKind.StandaloneQuiz,
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Active Recall Deck",
                    [
                        new BlueprintSelection("flashcard", true, 4, Modes: ["text"]),
                        new BlueprintSelection("fill-blank", true, 2, Modes: ["fuzzy"]),
                        new BlueprintSelection("match", true, 1),
                        new BlueprintSelection("classify", true, 1)
                    ])
                ]),

            CreatePreset(
                "quiz-mechanism-lab",
                "Mechanisms & Visual Lab Quiz",
                "Applied reasoning quiz featuring pathway ordering, differentiation tables, diagram relabeling, and error spotting.",
                BlueprintContainerKind.StandaloneQuiz,
                [
                    CreateComponent("q1", BlueprintComponentKind.Quiz, "Mechanisms & Lab",
                    [
                        new BlueprintSelection("mechanism", true, 2, Modes: ["parallel"]),
                        new BlueprintSelection("diff", true, 2, ModeCounts: new Dictionary<string, int> { ["fill"] = 1, ["spot-wrong"] = 1 }),
                        new BlueprintSelection("relabel", true, 1, Modes: ["bank"]),
                        new BlueprintSelection("spot-error", true, 1, Modes: ["requireFix"])
                    ])
                ])
        ];
    }

    private static WorkflowPreset CreatePreset(
        string id,
        string name,
        string description,
        BlueprintContainerKind container,
        IReadOnlyList<BlueprintComponent> components)
    {
        return new WorkflowPreset(
            Id: id,
            Name: name,
            Description: description,
            Container: container,
            Selections: null,
            Components: components,
            IsBuiltIn: true);
    }

    private static BlueprintComponent CreateComponent(
        string id,
        BlueprintComponentKind kind,
        string title,
        IReadOnlyList<BlueprintSelection> selections)
    {
        var comp = new BlueprintComponent(id, kind, title, selections);
        var expanded = SpecOrderExpander.Expand(comp, useGlobalIndexInId: true);
        return comp with { OrderedItems = expanded };
    }
}
