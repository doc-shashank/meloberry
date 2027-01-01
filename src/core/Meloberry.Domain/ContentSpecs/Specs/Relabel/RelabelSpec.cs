using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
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
        IReadOnlyList<double> Rect,
        IReadOnlyList<IReadOnlyList<double>>? Rects = null)
    {
        [JsonIgnore]
        public IReadOnlyList<IReadOnlyList<double>> EffectiveRects =>
            Rects is { Count: > 0 } ? Rects : (Rect is { Count: 4 } ? [Rect] : []);
    }

    [JsonConverter(typeof(RelabelIncludeEntryJsonConverter))]
    public sealed record RelabelIncludeEntry(
        string? Label,
        IReadOnlyList<string> Masks)
    {
        public static RelabelIncludeEntry Single(string mask) =>
            new(null, string.IsNullOrWhiteSpace(mask) ? [] : [mask.Trim()]);

        [JsonIgnore]
        public bool IsSingle =>
            string.IsNullOrWhiteSpace(Label) && Masks is { Count: 1 };
    }

    public sealed class RelabelIncludeEntryJsonConverter : JsonConverter<RelabelIncludeEntry>
    {
        public override RelabelIncludeEntry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                return RelabelIncludeEntry.Single(reader.GetString() ?? string.Empty);

            if (reader.TokenType == JsonTokenType.StartArray)
            {
                using var arrDoc = JsonDocument.ParseValue(ref reader);
                var masks = new List<string>();
                foreach (var el in arrDoc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String)
                    {
                        var s = el.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s)) masks.Add(s);
                    }
                }
                return new RelabelIncludeEntry(null, masks);
            }

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                using var objDoc = JsonDocument.ParseValue(ref reader);
                string? label = null;
                var masks = new List<string>();
                foreach (var prop in objDoc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "label", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var l = prop.Value.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(l)) label = l;
                    }
                    else if (string.Equals(prop.Name, "masks", StringComparison.OrdinalIgnoreCase) &&
                             prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in prop.Value.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.String)
                            {
                                var s = el.GetString()?.Trim();
                                if (!string.IsNullOrEmpty(s)) masks.Add(s);
                            }
                        }
                    }
                }
                return new RelabelIncludeEntry(label, masks);
            }

            throw new JsonException($"Unexpected token '{reader.TokenType}' when parsing relabel include entry.");
        }

        public override void Write(Utf8JsonWriter writer, RelabelIncludeEntry value, JsonSerializerOptions options)
        {
            if (value.IsSingle)
            {
                writer.WriteStringValue(value.Masks[0]);
                return;
            }

            writer.WriteStartObject();
            if (!string.IsNullOrWhiteSpace(value.Label))
                writer.WriteString("label", value.Label);
            writer.WritePropertyName("masks");
            writer.WriteStartArray();
            foreach (var mask in value.Masks ?? [])
                writer.WriteStringValue(mask);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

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
        IReadOnlyList<RelabelIncludeEntry>? Include = null,
        IReadOnlyList<IReadOnlyList<double>>? AvoidRects = null,
        bool UniformMaskWidth = false,
        bool ShuffleBank = true);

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
            box is not null &&
            HasValidNormalizedRect(box.Rect) &&
            (box.Rects is null || (box.Rects.Count > 0 && box.Rects.All(HasValidNormalizedRect)));

        public static bool ValidateRelabelBox(RelabelBox box) =>
            box is not null &&
            !string.IsNullOrWhiteSpace(box.Label) &&
            HasValidRelabelBoxBounds(box);

        public static IReadOnlyList<IReadOnlyList<double>>? ComputeUnmaskedAvoidRects(
            IReadOnlyList<RelabelBox> allSidecarBoxes,
            IEnumerable<IReadOnlyList<double>> activeRects)
        {
            if (allSidecarBoxes.Count == 0)
                return null;

            var active = activeRects.Where(r => r is { Count: 4 }).ToList();
            var avoid = new List<IReadOnlyList<double>>();
            foreach (var box in allSidecarBoxes)
            {
                if (box.Rect is not { Count: 4 })
                    continue;
                bool isUsed = active.Any(a =>
                    Math.Abs(a[0] - box.Rect[0]) < 1e-4 &&
                    Math.Abs(a[1] - box.Rect[1]) < 1e-4 &&
                    Math.Abs(a[2] - box.Rect[2]) < 1e-4 &&
                    Math.Abs(a[3] - box.Rect[3]) < 1e-4);
                if (!isUsed)
                    avoid.Add(box.Rect);
            }
            return avoid.Count > 0 ? avoid : null;
        }

        public static Result<IReadOnlyList<RelabelBox>> ParseMaskSidecarJson(
            string rawJson,
            IReadOnlyList<string> includeLabels) =>
            ParseMaskSidecarJson(
                rawJson,
                includeLabels?.Select(RelabelIncludeEntry.Single).ToList());

        public static Result<IReadOnlyList<RelabelBox>> ParseMaskSidecarJson(
            string rawJson,
            IReadOnlyList<RelabelIncludeEntry>? includeEntries = null)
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

                // Optional include filtering & multi-mask linking (tolerant cascade: exact -> normalized -> normalized substring -> compact alphanumeric)
                if (includeEntries is { Count: > 0 })
                {
                    var validEntries = includeEntries
                        .Where(e => e is not null && e.Masks is { Count: > 0 } && e.Masks.Any(m => !string.IsNullOrWhiteSpace(m)))
                        .ToList();

                    if (validEntries.Count > 0)
                    {
                        var selectedBoxes = new List<RelabelBox>();
                        var usedSingleIndices = new HashSet<int>();

                        foreach (var entry in validEntries)
                        {
                            var terms = entry.Masks
                                .Where(m => !string.IsNullOrWhiteSpace(m))
                                .Select(m => m.Trim())
                                .ToList();

                            if (entry.IsSingle)
                            {
                                var matchedIndices = FindMatchingSidecarIndices(boxes, terms[0]);
                                foreach (var mi in matchedIndices)
                                {
                                    if (usedSingleIndices.Add(mi))
                                        selectedBoxes.Add(boxes[mi]);
                                }
                            }
                            else
                            {
                                var groupRects = new List<IReadOnlyList<double>>();
                                var groupMatchedBoxes = new List<RelabelBox>();
                                var groupSeenIndices = new HashSet<int>();

                                foreach (var term in terms)
                                {
                                    var matchedIndices = FindMatchingSidecarIndices(boxes, term);
                                    if (matchedIndices.Count == 0)
                                    {
                                        var available = string.Join(", ", boxes.Select(b => $"'{b.Label}'"));
                                        var groupName = !string.IsNullOrWhiteSpace(entry.Label)
                                            ? entry.Label.Trim()
                                            : string.Join(" + ", terms);
                                        return new Error(
                                            "Relabel.UnmatchedLinkedMask",
                                            $"Linked mask term '{term}' in include group '{groupName}' did not match any box in masks sidecar. Available labels: {available}.",
                                            ErrorType.Validation);
                                    }

                                    // Prefer the first unmatched box in this group; fall back to first match
                                    int chosenIdx = matchedIndices.FirstOrDefault(mi => !groupSeenIndices.Contains(mi), matchedIndices[0]);
                                    if (groupSeenIndices.Add(chosenIdx))
                                    {
                                        var mb = boxes[chosenIdx];
                                        groupMatchedBoxes.Add(mb);
                                        groupRects.Add(mb.Rect);
                                    }
                                }

                                if (groupRects.Count > 0)
                                {
                                    string label = !string.IsNullOrWhiteSpace(entry.Label)
                                        ? entry.Label.Trim()
                                        : string.Join(" ", groupMatchedBoxes.Select(b => b.Label).Where(l => !string.IsNullOrWhiteSpace(l)));
                                    var combinedAliases = groupMatchedBoxes
                                        .SelectMany(b => b.Aliases)
                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                        .ToList();
                                    selectedBoxes.Add(new RelabelBox(
                                        0,
                                        label,
                                        combinedAliases,
                                        groupRects[0],
                                        groupRects.Count > 1 ? groupRects : null));
                                }
                            }
                        }

                        boxes = selectedBoxes;
                    }
                }

                var reindexed = new List<RelabelBox>(boxes.Count);
                for (int i = 0; i < boxes.Count; i++)
                    reindexed.Add(boxes[i] with { Index = i + 1 });

                return reindexed;
            }
        }

        internal static List<int> FindMatchingSidecarIndices(IReadOnlyList<RelabelBox> boxes, string term)
        {
            var matched = new List<int>();
            if (string.IsNullOrWhiteSpace(term) || boxes.Count == 0)
                return matched;

            // Tier 1: exact case-insensitive match
            for (int i = 0; i < boxes.Count; i++)
            {
                if (string.Equals(boxes[i].Label, term, StringComparison.OrdinalIgnoreCase) ||
                    boxes[i].Aliases.Any(a => string.Equals(a, term, StringComparison.OrdinalIgnoreCase)))
                {
                    matched.Add(i);
                }
            }
            if (matched.Count > 0) return matched;

            // Tier 2: normalized match (whitespace, dashes, slashes, punctuation)
            string normTerm = NormalizeLabelForMatch(term);
            if (normTerm.Length > 0)
            {
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (string.Equals(NormalizeLabelForMatch(boxes[i].Label), normTerm, StringComparison.Ordinal) ||
                        boxes[i].Aliases.Any(a => string.Equals(NormalizeLabelForMatch(a), normTerm, StringComparison.Ordinal)))
                    {
                        matched.Add(i);
                    }
                }
                if (matched.Count > 0) return matched;

                // Tier 3: normalized substring match
                for (int i = 0; i < boxes.Count; i++)
                {
                    string normLbl = NormalizeLabelForMatch(boxes[i].Label);
                    if (normLbl.Contains(normTerm, StringComparison.Ordinal) ||
                        boxes[i].Aliases.Any(a => NormalizeLabelForMatch(a).Contains(normTerm, StringComparison.Ordinal)))
                    {
                        matched.Add(i);
                    }
                }
                if (matched.Count > 0) return matched;
            }

            // Tier 4: compact alphanumeric match (handles minor OCR space/dash insertions like "Gp Ib" vs "GpIb")
            string compactTerm = NormalizeLabelCompact(term);
            if (compactTerm.Length >= 4)
            {
                for (int i = 0; i < boxes.Count; i++)
                {
                    string compactLbl = NormalizeLabelCompact(boxes[i].Label);
                    if (compactLbl.Length >= 4 &&
                        (string.Equals(compactLbl, compactTerm, StringComparison.Ordinal) ||
                         compactLbl.Contains(compactTerm, StringComparison.Ordinal) ||
                         boxes[i].Aliases.Any(a =>
                         {
                             string ca = NormalizeLabelCompact(a);
                             return ca.Length >= 4 && (string.Equals(ca, compactTerm, StringComparison.Ordinal) || ca.Contains(compactTerm, StringComparison.Ordinal));
                         })))
                    {
                        matched.Add(i);
                    }
                }
            }

            return matched;
        }

        internal static string NormalizeLabelForMatch(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var sb = new System.Text.StringBuilder(raw.Length);
            bool prevSpace = false;
            foreach (char ch in raw)
            {
                if (ch == '\u00AD') // soft hyphen
                    continue;
                char c = ch is '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212' ? '-' : char.ToLowerInvariant(ch);
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }

            string collapsed = sb.ToString().Trim();
            collapsed = collapsed.Replace(" / ", "/", StringComparison.Ordinal)
                                 .Replace("/ ", "/", StringComparison.Ordinal)
                                 .Replace(" /", "/", StringComparison.Ordinal)
                                 .Replace(" - ", "-", StringComparison.Ordinal)
                                 .Replace("- ", "-", StringComparison.Ordinal)
                                 .Replace(" -", "-", StringComparison.Ordinal);
            return collapsed.TrimEnd('.', ',', ';', ':');
        }

        internal static string NormalizeLabelCompact(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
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

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rl) && rl is not null
                ? (rl.Prompt ?? $"Relabel diagram ({rl.Boxes.Count} pins)", rl.Explanation)
                : null;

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
                {
                    var incArr = new JsonArray();
                    foreach (var entry in rel.Include)
                    {
                        if (entry.IsSingle)
                        {
                            incArr.Add(entry.Masks[0]);
                        }
                        else
                        {
                            var entryObj = new JsonObject();
                            if (!string.IsNullOrWhiteSpace(entry.Label))
                                entryObj["label"] = entry.Label;
                            entryObj["masks"] = new JsonArray(entry.Masks.Select(m => (JsonNode)m).ToArray());
                            incArr.Add(entryObj);
                        }
                    }
                    obj["include"] = incArr;
                }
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
                    if (b.Rects is { Count: > 1 })
                    {
                        var rectsArr = new JsonArray();
                        foreach (var r in b.Rects)
                            if (r is { Count: 4 })
                                rectsArr.Add(new JsonArray(r[0], r[1], r[2], r[3]));
                        if (rectsArr.Count > 1)
                            bObj["rects"] = rectsArr;
                    }
                    boxes.Add(bObj);
                }
                obj["boxes"] = boxes;
            }
            if (rel.Distractors is { Count: > 0 })
                obj["distractors"] = new JsonArray(rel.Distractors.Select(d => (JsonNode)d).ToArray());
            obj["fuzzy"] = rel.Fuzzy;
            if (rel.CaseSensitive) obj["caseSensitive"] = true;
            if (rel.UniformMaskWidth) obj["uniformMaskWidth"] = true;
            if (!rel.ShuffleBank) obj["shuffleBank"] = false;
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
            Func<string?, bool> isSafeRelativeAssetPath) =>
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
