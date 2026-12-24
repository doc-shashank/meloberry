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
                // Export/Inspect/Import portable .mbypkg v0 archives (packageVersion 0.0; SHA-256 verified; single-session or multi-session course pack)
                // Export:        mby pkg export <wsId> <desktop|android> [outPath.mbypkg] [--include-layout]
                // Export Course: mby pkg export-course <wsId1> [wsId2...] [--title "..."] [--description "..."] [--platform desktop|android] [-o outPath] [--include-layout]
                // Inspect:       mby pkg inspect <file.mbypkg>
                // Import:        mby pkg import <file.mbypkg> [destDir] [--copy | --overwrite]
                """,
            Command: "mby pkg <export|export-course|inspect|import> ...",
            Summary: "Exports SHA-256 verified single-session or multi-session Course Pack .mbypkg archives, inspects package metadata without touching the database, and imports with safe conflict handling.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("targetPlatform", "string", true, "Target package consumer.", ["desktop", "android"]),
                new("--include-layout", "boolean", false, "Bundle non-default global/entity layout overrides."),
                new("--copy", "boolean", false, "On import conflict, allocate fresh session ID(s) and rewrite internal cross-session links."),
                new("--overwrite", "boolean", false, "On import conflict, atomically replace existing session(s) in place."),
                new("outputPath", "string", false, "Optional .mbypkg output file path or directory."),
                new("destDir", "string", false, "Optional import destination directory (defaults to CWD).")
            ],
            Example: new { exportCmd = "mby pkg export Session_123 android ./chapter2.mbypkg --json", inspectCmd = "mby pkg inspect ./chapter2.mbypkg --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
