using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Domain.Pdf.Extraction;

/// <summary>
/// Built-in spec-aware PDF extraction preset defining optimal extraction defaults
/// for a target Meloberry content spec topic.
/// </summary>
public sealed record SpecExtractionPreset(
    string SpecTopic,
    string DisplayName,
    string Summary,
    bool ObfuscateLabels,
    bool DetectLabelsMetadataOnly,
    bool EmitCoords,
    bool IncludeCaptionInBitmap,
    TableOutputFormat TableFormat,
    bool SplitPanels,
    bool PreserveVectors,
    string PreferredTargetField)
{
    public static SpecExtractionPreset ForSpecTopic(string? specTopic)
    {
        var normalized = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "relabel" or "question-relabel" => new SpecExtractionPreset(
                SpecTopic: "relabel",
                DisplayName: "Relabel",
                Summary: "Masks text labels on the diagram and pre-loads normalized [0..1] boxes for interactive relabeling.",
                ObfuscateLabels: true,
                DetectLabelsMetadataOnly: false,
                EmitCoords: true,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "boxes"),

            "diagram-explore" or "diagram_explore" => new SpecExtractionPreset(
                SpecTopic: "diagram-explore",
                DisplayName: "Diagram Explore",
                Summary: "Keeps diagram labels crisp and pre-loads normalized [0..1] hotspot regions for interactive exploration.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: true,
                EmitCoords: true,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "hotspots"),

            "table" => new SpecExtractionPreset(
                SpecTopic: "table",
                DisplayName: "Table",
                Summary: "Extracts structured GFM Markdown headers & rows alongside a reference bitmap crop.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Both,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "table"),

            "image" => new SpecExtractionPreset(
                SpecTopic: "image",
                DisplayName: "Image",
                Summary: "Extracts clean figure bitmap without baked caption and populates structured caption & alt metadata.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "image"),

            _ => new SpecExtractionPreset(
                SpecTopic: string.IsNullOrWhiteSpace(normalized) ? "question-image" : normalized,
                DisplayName: string.IsNullOrWhiteSpace(normalized) ? "Question Image" : normalized,
                Summary: "Attaches a crisp unmasked figure bitmap to imagePath while preserving existing question text and options.",
                ObfuscateLabels: false,
                DetectLabelsMetadataOnly: false,
                EmitCoords: false,
                IncludeCaptionInBitmap: false,
                TableFormat: TableOutputFormat.Image,
                SplitPanels: false,
                PreserveVectors: false,
                PreferredTargetField: "imagePath")
        };
    }

    public static bool IsTableTarget(string? specTopic) =>
        string.Equals((specTopic ?? string.Empty).Trim(), "table", StringComparison.OrdinalIgnoreCase);

    public static bool PrefersLabelCoords(string? specTopic)
    {
        var t = (specTopic ?? string.Empty).Trim().ToLowerInvariant();
        return t is "relabel" or "question-relabel" or "diagram-explore" or "diagram_explore";
    }
}
