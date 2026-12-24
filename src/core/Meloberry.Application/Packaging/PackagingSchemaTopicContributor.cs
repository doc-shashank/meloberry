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
                // Export/Import portable .mbypkg archive (v0 schema, packageVersion 0.0; desktop or android target)
                // Export: mby pkg export <wsId> <desktop|android> [outPath.mbypkg] [--include-layout]
                // Import: mby pkg import <file.mbypkg> [destDir]
                """,
            Command: "mby pkg export <wsId> <desktop|android> [outPath] [--include-layout] | mby pkg import <file.mbypkg> [destDir]",
            Summary: "Mandatory lint runs before export; default export writes <wsId>.mbypkg into the workspace's project root or parent directory.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("targetPlatform", "string", true, "Target package consumer.", ["desktop", "android"]),
                new("--include-layout", "boolean", false, "Bundle non-default global/entity layout overrides."),
                new("outputPath", "string", false, "Optional .mbypkg output file path or directory."),
                new("destDir", "string", false, "Optional import destination directory (defaults to CWD).")
            ],
            Example: new { exportCmd = "mby pkg export Session_123 android ./chapter2.mbypkg --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
