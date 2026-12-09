using System.Text.Json;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record RelabelBox(
        int Index,
        string Label,
        IReadOnlyList<string> Aliases,
        double X,
        double Y,
        double W,
        double H);

    public sealed record RelabelImagePayload(
        string ImagePath,
        string? Prompt,
        string Mode,
        string Style,
        IReadOnlyList<RelabelBox> Boxes,
        IReadOnlyList<string> Distractors,
        bool Fuzzy,
        bool CaseSensitive,
        string? Explanation,
        string? SourceMasksPath = null,
        IReadOnlyList<string>? IncludeLabels = null);

    public static partial class Phase2PayloadRules
    {
        public static readonly IReadOnlyList<string> RelabelModes =
            ["reveal", "bank", "recall"];

        public static readonly IReadOnlyList<string> RelabelStyles =
            ["solid", "blur", "pixelate", "whiteout"];

        public static bool IsValidRelabelMode(string? mode) =>
            !string.IsNullOrWhiteSpace(mode) &&
            RelabelModes.Contains(mode.Trim(), StringComparer.OrdinalIgnoreCase);

        public static string NormalizeRelabelMode(string? mode) =>
            string.IsNullOrWhiteSpace(mode) ? string.Empty : mode.Trim().ToLowerInvariant();

        public static bool IsValidRelabelStyle(string? style) =>
            !string.IsNullOrWhiteSpace(style) &&
            RelabelStyles.Contains(style.Trim(), StringComparer.OrdinalIgnoreCase);

        public static string NormalizeRelabelStyle(string? style) =>
            string.IsNullOrWhiteSpace(style) ? string.Empty : style.Trim().ToLowerInvariant();

        public static bool HasValidNormalizedBox(double x, double y, double w, double h) =>
            double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(w) && double.IsFinite(h) &&
            x >= 0.0 && y >= 0.0 && w > 0.0 && h > 0.0 &&
            x + w <= 1.001 && y + h <= 1.001;

        public static bool HasValidRelabelBoxBounds(RelabelBox box) =>
            HasValidNormalizedBox(box.X, box.Y, box.W, box.H);

        public static bool ValidateRelabelBox(RelabelBox box) =>
            box is not null &&
            !string.IsNullOrWhiteSpace(box.Label) &&
            HasValidRelabelBoxBounds(box);

        public static Result<IReadOnlyList<RelabelBox>> ParseMaskSidecarJson(
            string rawJson,
            IReadOnlyList<string>? includeLabels = null)
        {
            if (string.IsNullOrWhiteSpace(rawJson))
                return new Error("Relabel.InvalidSidecar", "Relabel masks sidecar JSON cannot be empty.", ErrorType.Validation);

            var cleaned = rawJson.TrimStart('\uFEFF');
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(cleaned, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
            }
            catch (JsonException ex)
            {
                return new Error("Relabel.InvalidSidecar", $"Invalid relabel sidecar JSON: {ex.Message}", ErrorType.Validation);
            }

            using (doc)
            {
                var root = doc.RootElement;
                var boxes = new List<RelabelBox>();

                // Format A: melomg --meta (.meta.json) with pixelWidth, pixelHeight & appliedMasks[]
                if (root.ValueKind == JsonValueKind.Object &&
                    TryGetJsonPropIgnoreCase(root, "appliedMasks", out var appliedEl) &&
                    appliedEl.ValueKind == JsonValueKind.Array)
                {
                    if (!TryGetJsonDouble(root, "pixelWidth", out double imgW) || imgW <= 0 ||
                        !TryGetJsonDouble(root, "pixelHeight", out double imgH) || imgH <= 0)
                    {
                        return new Error("Relabel.InvalidSidecar", "melomg '.meta.json' sidecar must include positive 'pixelWidth' and 'pixelHeight'.", ErrorType.Validation);
                    }

                    int idx = 0;
                    foreach (var item in appliedEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            return new Error("Relabel.InvalidSidecar", $"melomg appliedMasks[{idx}] must be a JSON object.", ErrorType.Validation);
                        if (!TryGetJsonDouble(item, "pixelX", out double px) ||
                            !TryGetJsonDouble(item, "pixelY", out double py) ||
                            !TryGetJsonDouble(item, "pixelWidth", out double pw) ||
                            !TryGetJsonDouble(item, "pixelHeight", out double ph))
                        {
                            return new Error("Relabel.InvalidSidecar", $"melomg appliedMasks[{idx}] is missing numeric pixelX/pixelY/pixelWidth/pixelHeight.", ErrorType.Validation);
                        }

                        double x = Math.Clamp(px / imgW, 0.0, 1.0);
                        double y = Math.Clamp(py / imgH, 0.0, 1.0);
                        double w = Math.Clamp(pw / imgW, 0.0, 1.0 - x);
                        double h = Math.Clamp(ph / imgH, 0.0, 1.0 - y);

                        string label = TryGetJsonString(item, "text", out var txt)
                            ? txt.Trim()
                            : (TryGetJsonString(item, "label", out var lbl) ? lbl.Trim() : string.Empty);
                        var aliases = ReadStringArrayProp(item, "aliases");
                        boxes.Add(new RelabelBox(++idx, label, aliases, x, y, w, h));
                    }
                }
                else
                {
                    // Format B: normalized .masks.json ({ boxes: [...] } | { masks: [...] } | [...])
                    JsonElement arrEl;
                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        arrEl = root;
                    }
                    else if (root.ValueKind == JsonValueKind.Object &&
                             TryGetJsonPropIgnoreCase(root, "boxes", out var bEl) &&
                             bEl.ValueKind == JsonValueKind.Array)
                    {
                        arrEl = bEl;
                    }
                    else if (root.ValueKind == JsonValueKind.Object &&
                             TryGetJsonPropIgnoreCase(root, "masks", out var mEl) &&
                             mEl.ValueKind == JsonValueKind.Array)
                    {
                        arrEl = mEl;
                    }
                    else
                    {
                        return new Error("Relabel.InvalidSidecar", "Relabel sidecar JSON must be an array or an object with 'boxes', 'masks', or melomg 'appliedMasks'.", ErrorType.Validation);
                    }

                    int idx = 0;
                    foreach (var item in arrEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            return new Error("Relabel.InvalidSidecar", $"Sidecar box entry [{idx}] must be a JSON object.", ErrorType.Validation);

                        string label = TryGetJsonString(item, "label", out var lbl)
                            ? lbl.Trim()
                            : (TryGetJsonString(item, "text", out var txt) ? txt.Trim() : string.Empty);
                        var aliases = ReadStringArrayProp(item, "aliases");

                        if (!TryReadNormalizedCoords(item, out double x, out double y, out double w, out double h))
                            return new Error("Relabel.InvalidSidecar", $"Sidecar box entry [{idx}] must specify numeric 'rect: [x,y,w,h]', 'box: {{x,y,w,h}}', or 'x,y,w,h'.", ErrorType.Validation);

                        boxes.Add(new RelabelBox(++idx, label, aliases, x, y, w, h));
                    }
                }

                // Optional include filtering (case-insensitive: exact match first, fallback substring)
                if (includeLabels is { Count: > 0 })
                {
                    var wanted = includeLabels
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Select(s => s.Trim())
                        .ToList();

                    if (wanted.Count > 0)
                    {
                        var matchedIndices = new HashSet<int>();
                        foreach (var term in wanted)
                        {
                            bool anyExact = false;
                            for (int i = 0; i < boxes.Count; i++)
                            {
                                if (string.Equals(boxes[i].Label, term, StringComparison.OrdinalIgnoreCase) ||
                                    boxes[i].Aliases.Any(a => string.Equals(a, term, StringComparison.OrdinalIgnoreCase)))
                                {
                                    matchedIndices.Add(i);
                                    anyExact = true;
                                }
                            }
                            if (!anyExact)
                            {
                                for (int i = 0; i < boxes.Count; i++)
                                {
                                    if (boxes[i].Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                        boxes[i].Aliases.Any(a => a.Contains(term, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        matchedIndices.Add(i);
                                    }
                                }
                            }
                        }

                        boxes = boxes
                            .Where((_, i) => matchedIndices.Contains(i))
                            .ToList();
                    }
                }

                var reindexed = new List<RelabelBox>(boxes.Count);
                for (int i = 0; i < boxes.Count; i++)
                    reindexed.Add(boxes[i] with { Index = i + 1 });

                return reindexed;
            }
        }

        private static bool TryGetJsonPropIgnoreCase(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in obj.EnumerateObject())
                {
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = p.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static bool TryGetJsonString(JsonElement obj, string name, out string value)
        {
            if (TryGetJsonPropIgnoreCase(obj, name, out var el) && el.ValueKind == JsonValueKind.String)
            {
                value = el.GetString() ?? string.Empty;
                return true;
            }
            value = string.Empty;
            return false;
        }

        private static bool TryGetJsonDouble(JsonElement obj, string name, out double value)
        {
            if (TryGetJsonPropIgnoreCase(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value))
                return true;
            value = 0;
            return false;
        }

        private static IReadOnlyList<string> ReadStringArrayProp(JsonElement obj, string name)
        {
            if (!TryGetJsonPropIgnoreCase(obj, name, out var el) || el.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                }
            }
            return list;
        }

        private static bool TryReadNormalizedCoords(JsonElement item, out double x, out double y, out double w, out double h)
        {
            x = y = w = h = 0;
            if (TryGetJsonPropIgnoreCase(item, "rect", out var rectEl) && rectEl.ValueKind == JsonValueKind.Array && rectEl.GetArrayLength() == 4)
            {
                return rectEl[0].ValueKind == JsonValueKind.Number && rectEl[0].TryGetDouble(out x) &&
                       rectEl[1].ValueKind == JsonValueKind.Number && rectEl[1].TryGetDouble(out y) &&
                       rectEl[2].ValueKind == JsonValueKind.Number && rectEl[2].TryGetDouble(out w) &&
                       rectEl[3].ValueKind == JsonValueKind.Number && rectEl[3].TryGetDouble(out h);
            }
            if (TryGetJsonPropIgnoreCase(item, "box", out var boxEl) && boxEl.ValueKind == JsonValueKind.Object)
            {
                return TryGetJsonDouble(boxEl, "x", out x) &&
                       TryGetJsonDouble(boxEl, "y", out y) &&
                       TryGetJsonDouble(boxEl, "w", out w) &&
                       TryGetJsonDouble(boxEl, "h", out h);
            }
            return TryGetJsonDouble(item, "x", out x) &&
                   TryGetJsonDouble(item, "y", out y) &&
                   TryGetJsonDouble(item, "w", out w) &&
                   TryGetJsonDouble(item, "h", out h);
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Relabel
{
    public sealed class RelabelSpecDescriptor : IContentSpecDescriptor
    {
        public static RelabelSpecDescriptor Instance { get; } = new();

        public string Topic => "relabel";
        public string Category => "question";
        public string DisplayName => "Diagram Relabel";
        public QuestionType? QuestionType => Ir.QuestionType.RelabelImage;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rel) &&
                !string.IsNullOrWhiteSpace(rel?.ImagePath))
            {
                assets.Add(rel.ImagePath);
            }
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var rel) &&
            rel is not null &&
            !string.IsNullOrWhiteSpace(rel.ImagePath) &&
            isSafeRelativeAssetPath(rel.ImagePath) &&
            Phase2PayloadRules.IsValidRelabelMode(rel.Mode) &&
            Phase2PayloadRules.IsValidRelabelStyle(rel.Style) &&
            rel.Boxes is { Count: >= 1 } &&
            rel.Boxes.All(b => b is not null && Phase2PayloadRules.ValidateRelabelBox(b));
    }
}
