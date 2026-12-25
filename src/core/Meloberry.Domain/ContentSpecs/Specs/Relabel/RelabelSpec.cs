using System.Text.Json;
using System.Text.Json.Nodes;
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
        IReadOnlyList<double> Rect);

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
        string? MasksPath = null,
        IReadOnlyList<string>? Include = null);

    public static partial class PayloadRules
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

        public static bool HasValidNormalizedRect(IReadOnlyList<double>? rect) =>
            rect is { Count: 4 } && HasValidNormalizedBox(rect[0], rect[1], rect[2], rect[3]);

        public static bool HasValidRelabelBoxBounds(RelabelBox box) =>
            HasValidNormalizedRect(box.Rect);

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

                // Canonical PDF sidecar (.meta.json) with pixelWidth, pixelHeight & appliedMasks[]
                if (root.ValueKind != JsonValueKind.Object ||
                    !TryGetJsonPropIgnoreCase(root, "appliedMasks", out var appliedEl) ||
                    appliedEl.ValueKind != JsonValueKind.Array)
                {
                    return new Error("Relabel.InvalidSidecar", "Relabel '.meta.json' sidecar must be a JSON object with 'pixelWidth', 'pixelHeight', and 'appliedMasks'.", ErrorType.Validation);
                }

                if (!TryGetJsonDouble(root, "pixelWidth", out double imgW) || imgW <= 0 ||
                    !TryGetJsonDouble(root, "pixelHeight", out double imgH) || imgH <= 0)
                {
                    return new Error("Relabel.InvalidSidecar", "PDF '.meta.json' sidecar must include positive 'pixelWidth' and 'pixelHeight'.", ErrorType.Validation);
                }

                int idx = 0;
                foreach (var item in appliedEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        return new Error("Relabel.InvalidSidecar", $"PDF sidecar appliedMasks[{idx}] must be a JSON object.", ErrorType.Validation);
                    if (!TryGetJsonDouble(item, "pixelX", out double px) ||
                        !TryGetJsonDouble(item, "pixelY", out double py) ||
                        !TryGetJsonDouble(item, "pixelWidth", out double pw) ||
                        !TryGetJsonDouble(item, "pixelHeight", out double ph))
                    {
                        return new Error("Relabel.InvalidSidecar", $"PDF sidecar appliedMasks[{idx}] is missing numeric pixelX/pixelY/pixelWidth/pixelHeight.", ErrorType.Validation);
                    }

                    double x = Math.Clamp(px / imgW, 0.0, 1.0);
                    double y = Math.Clamp(py / imgH, 0.0, 1.0);
                    double w = Math.Clamp(pw / imgW, 0.0, 1.0 - x);
                    double h = Math.Clamp(ph / imgH, 0.0, 1.0 - y);

                    string label = TryGetJsonString(item, "text", out var txt)
                        ? txt.Trim()
                        : string.Empty;
                    var aliases = ReadStringArrayProp(item, "aliases");
                    boxes.Add(new RelabelBox(++idx, label, aliases, [x, y, w, h]));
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
        public bool IsCompositeQuestion => true;
        public long EasyCeilingMs => 35_000;
        public long HardFloorMs => 180_000;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rel) &&
                !string.IsNullOrWhiteSpace(rel?.ImagePath))
            {
                assets.Add(rel.ImagePath);
            }
        }

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rel) ||
                rel is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(rel.Prompt)) yield return rel.Prompt;
            if (rel.Boxes is not null)
                foreach (var b in rel.Boxes)
                    if (!string.IsNullOrWhiteSpace(b.Label)) yield return b.Label;
            if (!string.IsNullOrWhiteSpace(rel.Explanation)) yield return rel.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "imagePath"))
                return (false, "Relabel spec requires a non-empty 'imagePath'.");
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "masksPath") &&
                !SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "boxes"))
            {
                return (false, "Relabel spec requires either 'masksPath' or a non-empty 'boxes' array.");
            }
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            requiresPlaceholderImage = true;
            var mode = SpecDescriptorHelpers.FirstMatchingToken(subtypeTokens, "reveal", "bank", "recall") ?? "bank";
            var style = SpecDescriptorHelpers.FirstMatchingToken(subtypeTokens, "solid", "blur", "pixelate", "whiteout") ?? "solid";
            return new JsonObject
            {
                ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                ["prompt"] = "Identify the labeled structures.",
                ["mode"] = mode,
                ["style"] = style,
                ["boxes"] = new JsonArray(
                    new JsonObject
                    {
                        ["label"] = "Structure A",
                        ["rect"] = new JsonArray(0.15, 0.2, 0.25, 0.12)
                    })
            };
        }

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rel) ||
                rel is null)
                return null;

            var obj = new JsonObject
            {
                ["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(rel.ImagePath) ?? string.Empty,
                ["mode"] = rel.Mode,
                ["style"] = rel.Style
            };
            if (!string.IsNullOrWhiteSpace(rel.Prompt)) obj["prompt"] = rel.Prompt;
            if (!string.IsNullOrWhiteSpace(rel.MasksPath))
            {
                obj["masksPath"] = SpecDescriptorHelpers.NormalizeAsset(rel.MasksPath);
                if (rel.Include is { Count: > 0 })
                    obj["include"] = new JsonArray(rel.Include.Select(i => (JsonNode)i).ToArray());
            }
            else
            {
                var boxes = new JsonArray();
                foreach (var b in rel.Boxes ?? [])
                {
                    var bObj = new JsonObject { ["label"] = b.Label };
                    if (b.Aliases is { Count: > 0 })
                        bObj["aliases"] = new JsonArray(b.Aliases.Select(a => (JsonNode)a).ToArray());
                    if (b.Rect is { Count: 4 })
                        bObj["rect"] = new JsonArray(b.Rect[0], b.Rect[1], b.Rect[2], b.Rect[3]);
                    boxes.Add(bObj);
                }
                obj["boxes"] = boxes;
            }
            if (rel.Distractors is { Count: > 0 })
                obj["distractors"] = new JsonArray(rel.Distractors.Select(d => (JsonNode)d).ToArray());
            obj["fuzzy"] = rel.Fuzzy;
            if (rel.CaseSensitive) obj["caseSensitive"] = true;
            if (!string.IsNullOrWhiteSpace(rel.Explanation)) obj["explanation"] = rel.Explanation;
            return obj;
        }

        public string? InferQuestionSubtype(Question question) =>
            PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) &&
            !string.IsNullOrWhiteSpace(rel?.Mode)
                ? rel.Mode
                : null;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var rel) &&
            rel is not null &&
            !string.IsNullOrWhiteSpace(rel.ImagePath) &&
            isSafeRelativeAssetPath(rel.ImagePath) &&
            PayloadRules.IsValidRelabelMode(rel.Mode) &&
            PayloadRules.IsValidRelabelStyle(rel.Style) &&
            rel.Boxes is { Count: >= 1 } &&
            rel.Boxes.All(b => b is not null && PayloadRules.ValidateRelabelBox(b));
    }
}
