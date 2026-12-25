using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meloberry.Domain.ContentSpecs.Ir;

/// <summary>
/// Back-link metadata connecting an article block or study question card back to its originating PDF page/region.
/// </summary>
[JsonConverter(typeof(SourceCitationJsonConverter))]
public sealed class SourceCitation
{
    private SourceCitation(
        int pageNumber,
        string? documentId = null,
        string? sourceTitle = null,
        string? sourcePath = null,
        string? figureId = null,
        double[]? region = null)
    {
        PageNumber = pageNumber;
        DocumentId = documentId;
        SourceTitle = sourceTitle;
        SourcePath = sourcePath;
        FigureId = figureId;
        Region = region;
    }

    public int PageNumber { get; }
    public string? DocumentId { get; }
    public string? SourceTitle { get; }
    public string? SourcePath { get; }
    public string? FigureId { get; }
    public double[]? Region { get; }

    public static SourceCitation? TryCreate(
        int pageNumber,
        string? documentId = null,
        string? sourceTitle = null,
        string? sourcePath = null,
        string? figureId = null,
        IReadOnlyList<double>? region = null)
    {
        if (pageNumber < 1)
            return null;

        double[]? normalizedRegion = null;
        if (region is { Count: 4 } &&
            region.All(v => double.IsFinite(v)) &&
            region[2] > 0 && region[3] > 0)
        {
            normalizedRegion =
            [
                Math.Round(region[0], 4),
                Math.Round(region[1], 4),
                Math.Round(region[2], 4),
                Math.Round(region[3], 4)
            ];
        }

        return new SourceCitation(
            pageNumber,
            string.IsNullOrWhiteSpace(documentId) ? null : documentId.Trim(),
            string.IsNullOrWhiteSpace(sourceTitle) ? null : sourceTitle.Trim(),
            string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath.Trim(),
            string.IsNullOrWhiteSpace(figureId) ? null : figureId.Trim(),
            normalizedRegion);
    }

    public string ToDisplayLabel()
    {
        if (!string.IsNullOrWhiteSpace(SourceTitle))
        {
            var title = SourceTitle.Trim();
            if (title.Length > 34) title = title[..31].TrimEnd() + "...";
            return $"{title} · p. {PageNumber}";
        }
        return $"p. {PageNumber}";
    }

    private sealed class SourceCitationJsonConverter : JsonConverter<SourceCitation>
    {
        public override SourceCitation? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            int pageNumber = 0;
            string? documentId = null;
            string? sourceTitle = null;
            string? sourcePath = null;
            string? figureId = null;
            double[]? region = null;

            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.Equals("pageNumber", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var pn))
                {
                    pageNumber = pn;
                }
                else if (prop.Name.Equals("documentId", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    documentId = prop.Value.GetString();
                }
                else if (prop.Name.Equals("sourceTitle", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    sourceTitle = prop.Value.GetString();
                }
                else if (prop.Name.Equals("sourcePath", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    sourcePath = prop.Value.GetString();
                }
                else if (prop.Name.Equals("figureId", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    figureId = prop.Value.GetString();
                }
                else if (prop.Name.Equals("region", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() == 4)
                {
                    var arr = new double[4];
                    int i = 0;
                    bool ok = true;
                    foreach (var el in prop.Value.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out arr[i++]))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok) region = arr;
                }
            }

            return TryCreate(pageNumber, documentId, sourceTitle, sourcePath, figureId, region);
        }

        public override void Write(Utf8JsonWriter writer, SourceCitation value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("pageNumber", value.PageNumber);
            if (!string.IsNullOrWhiteSpace(value.DocumentId))
                writer.WriteString("documentId", value.DocumentId);
            if (!string.IsNullOrWhiteSpace(value.SourceTitle))
                writer.WriteString("sourceTitle", value.SourceTitle);
            if (!string.IsNullOrWhiteSpace(value.SourcePath))
                writer.WriteString("sourcePath", value.SourcePath);
            if (!string.IsNullOrWhiteSpace(value.FigureId))
                writer.WriteString("figureId", value.FigureId);
            if (value.Region is { Length: 4 })
            {
                writer.WriteStartArray("region");
                foreach (var v in value.Region)
                    writer.WriteNumberValue(v);
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
    }
}
