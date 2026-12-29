using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Workspaces.Presets;

public sealed class PresetSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "preset";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "Workflow & Component Presets";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Validated workflow & component blueprint presets (.mbypreset formatVersion 0)
                // List:   mby preset list [--json]
                // Show:   mby preset show <presetId> [--json]
                // Apply:  mby preset apply <presetId> [sessionId] [--comp <compId>] [--force] [--json]
                //         mby preset apply --file <file.mbypreset> [sessionId] [--comp <compId>] [--force] [--json]
                // Save:   mby preset save <file.mbypreset|-> [--json]
                //         mby preset save --from-session [sessionId] --name <name> [--desc <desc>] [--json]
                // Export: mby preset export [sessionId] -o <out.mbypreset> [--comp <compId>] [--name <name>] [--desc <desc>] [--save] [--json]
                // Import: mby preset import <file.mbypreset> [--json]
                // Delete: mby preset rm <presetId> [--json]
                // WARNING: 'mby preset apply' replaces all components/blocks/questions/link cards in scope with empty PendingSpecs placeholders.
                //          Overwriting authored content requires '--force' and may lead to unintended outcomes.
                """,
            Command: "mby preset <list|show|apply|save|export|import|rm> ...",
            Summary: "Manages reusable, strictly validated workflow and component presets (.mbypreset formatVersion 0). Applying a preset replaces existing items in scope with empty PendingSpecs placeholders (destructive overwrite guard requires --force when authored content exists).",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("formatVersion", "integer", true, "Must be 0."),
                new("scope", "string", true, "'workflow' (full session) or 'component' (single component).", ["workflow", "component"]),
                new("name", "string", true, "Non-empty preset display name (max 120 characters)."),
                new("description", "string", false, "Optional preset description."),
                new("workflowPreset", "object", false, "Required when scope='workflow': {id?, name, description, components: [{id?, kind ('article'|'quiz'|'caseStudy'), title, orderedItems: [{id?, topic, instanceNumber, subtype?, notes?, stageIndex?}]}]}."),
                new("componentPreset", "object", false, "Required when scope='component': {id?, kind ('article'|'quiz'|'caseStudy'), title, orderedItems: [...]}."),
                new("--force", "boolean", false, "Required by 'preset apply' when replacing existing authored content; destructive and may lead to unintended outcomes.")
            ],
            Example: new
            {
                formatVersion = 0,
                scope = "workflow",
                name = "Cardiology Blueprint",
                description = "Article plus mixed recall check",
                workflowPreset = new
                {
                    id = "custom-cardio-blueprint",
                    name = "Cardiology Blueprint",
                    description = "Article plus mixed recall check",
                    components = new object[]
                    {
                        new
                        {
                            id = "art_1",
                            kind = "article",
                            title = "Core Concepts",
                            orderedItems = new object[]
                            {
                                new { id = "intro_1", topic = "text", instanceNumber = 1 },
                                new { id = "pearl_1", topic = "callout", instanceNumber = 1, subtype = "pearl" }
                            }
                        },
                        new
                        {
                            id = "quiz_1",
                            kind = "quiz",
                            title = "Concept Check",
                            orderedItems = new object[]
                            {
                                new { id = "mcq_1", topic = "mcq", instanceNumber = 1, subtype = "single" }
                            }
                        }
                    }
                }
            },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
