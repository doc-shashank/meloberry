using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Packaging;

public sealed class PackagingSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "pkg";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "Package Export/Import";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Export or unpack portable .mbypkg archives (single-session or multi-session course pack)
                // Export:        mby pkg export <wsId...> [--platform desktop|android] [-o outPath] [--title "..."] [--desc "..."] [--include-layout] [--skip-invalid]
                // Open For Edit: mby pkg open-for-edit <file.mbypkg> [-o dir] [--activate-bridge]
                """,
            Command: "mby pkg <export|open-for-edit> ...",
            Summary: "Exports portable single-session or multi-session Course Pack .mbypkg archives, or unpacks single-session packages for editing. Use Meloberry Studio to inspect or import packages.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("--platform", "string", false, "Target package consumer (defaults to 'desktop').", ["desktop", "android"]),
                new("-o, --out", "string", false, "Optional .mbypkg output file path or target editable folder for 'pkg open-for-edit'."),
                new("--title", "string", false, "Optional Course Pack display title (creates a course pack)."),
                new("--desc", "string", false, "Optional Course Pack description."),
                new("--include-layout", "boolean", false, "Bundle non-default global/entity layout overrides."),
                new("--skip-invalid", "boolean", false, "Opt-in partial export: omit incomplete/lint-failing items and report skippedItems[]."),
                new("--activate-bridge", "boolean", false, "Also write AGENTS.md, mby_builder.py, and ./docs/ during 'pkg open-for-edit'.")
            ],
            Example: new
            {
                exportCmd = "mby pkg export Session_2026... --platform android -o ./chapter2.mbypkg --json",
                courseExportCmd = "mby pkg export Session_A Session_B --platform desktop --title \"Cardiology\" -o ./cardiology.mbypkg --json",
                openForEditCmd = "mby pkg open-for-edit ./chapter2.mbypkg -o ./edit_ws --activate-bridge --json"
            },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
