using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record DiagramHotspot(
        int Index,
        string Label,
        string Note,
        IReadOnlyList<double> Rect,
        IReadOnlyList<IReadOnlyList<double>>? Rects = null,
        IReadOnlyList<string>? Masks = null)
    {
        [JsonIgnore]
        public IReadOnlyList<IReadOnlyList<double>> EffectiveRects =>
            Rects is { Count: > 0 } ? Rects : (Rect is { Count: 4 } ? [Rect] : []);
    }

    public sealed record DiagramExplorePayload(
        string ImagePath,
        string? Title,
        string? Caption,
        IReadOnlyList<DiagramHotspot> Hotspots,
        string? MasksPath = null,
        IReadOnlyList<IReadOnlyList<double>>? AvoidRects = null);

    public sealed record DiagramHotspotAnnotation(
        string Label,
        string Note,
        IReadOnlyList<string>? Masks = null);

    public static partial class PayloadRules
    {
        public const int MaxHotspots = 20;

        public static bool HasValidDiagramHotspotBounds(DiagramHotspot hotspot) =>
            hotspot is not null &&
            HasValidNormalizedRect(hotspot.Rect) &&
            (hotspot.Rects is null || (hotspot.Rects.Count > 0 && hotspot.Rects.All(HasValidNormalizedRect)));

        public static Result<IReadOnlyList<DiagramHotspot>> ResolveHotspotsFromSidecar(
            IReadOnlyList<RelabelBox> sidecarBoxes,
            IReadOnlyList<DiagramHotspotAnnotation> annotations)
        {
            if (sidecarBoxes.Count == 0)
                return new Error("DiagramExplore.EmptySidecarBoxes", "Masks sidecar does not contain any bounding boxes.", ErrorType.Validation);
            if (annotations.Count == 0)
                return new Error("DiagramExplore.EmptyHotspots", "Diagram Explorer requires at least one annotated hotspot.", ErrorType.Validation);

            var hotspots = new List<DiagramHotspot>(annotations.Count);
            for (int i = 0; i < annotations.Count; i++)
            {
                var ann = annotations[i];
                var maskTerms = ann.Masks?
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Select(m => m.Trim())
                    .ToList();

                if (maskTerms is { Count: >= 1 })
                {
                    var groupRects = new List<IReadOnlyList<double>>();
                    var seenIndices = new HashSet<int>();
                    foreach (var term in maskTerms)
                    {
                        var matched = MatchSidecarBoxForHotspot(sidecarBoxes, term, seenIndices);
                        if (matched is null)
                        {
                            var available = string.Join(", ", sidecarBoxes.Select(b => $"'{b.Label}'"));
                            return new Error(
                                "DiagramExplore.UnmatchedHotspot",
                                $"Hotspot '{ann.Label}' linked mask '{term}' did not match any box in masks sidecar. Available labels: {available}.",
                                ErrorType.Validation);
                        }
                        if (seenIndices.Add(matched.Value.Index))
                            groupRects.Add(matched.Value.Box.Rect);
                    }

                    string displayLabel = !string.IsNullOrWhiteSpace(ann.Label)
                        ? ann.Label.Trim()
                        : string.Join(" ", maskTerms);
                    hotspots.Add(new DiagramHotspot(
                        i,
                        displayLabel,
                        ann.Note,
                        groupRects[0],
                        groupRects.Count > 1 ? groupRects : null));
                    continue;
                }

                var target = ann.Label.Trim();
                var matchedSingle = MatchSidecarBoxForHotspot(sidecarBoxes, target, null);
                if (matchedSingle is null)
                {
                    var available = string.Join(", ", sidecarBoxes.Select(b => $"'{b.Label}'"));
                    return new Error(
                        "DiagramExplore.UnmatchedHotspot",
                        $"Hotspot label '{ann.Label}' did not match any box in masks sidecar. Available labels: {available}.",
                        ErrorType.Validation);
                }

                hotspots.Add(new DiagramHotspot(i, matchedSingle.Value.Box.Label, ann.Note, matchedSingle.Value.Box.Rect));
            }

            return hotspots;
        }

        private static (int Index, RelabelBox Box)? MatchSidecarBoxForHotspot(
            IReadOnlyList<RelabelBox> sidecarBoxes,
            string target,
            HashSet<int>? preferNotIn)
        {
            if (string.IsNullOrWhiteSpace(target))
                return null;

            (int Index, RelabelBox Box)? Pick(Func<RelabelBox, bool> predicate)
            {
                int? fallbackIdx = null;
                for (int i = 0; i < sidecarBoxes.Count; i++)
                {
                    if (!predicate(sidecarBoxes[i]))
                        continue;
                    if (preferNotIn is null || !preferNotIn.Contains(i))
                        return (i, sidecarBoxes[i]);
                    fallbackIdx ??= i;
                }
                return fallbackIdx is int fi ? (fi, sidecarBoxes[fi]) : null;
            }

            var normTarget = NormalizeLabelForMatch(target);
            var compactTarget = NormalizeLabelCompact(target);

            return Pick(b =>
                       string.Equals(b.Label, target, StringComparison.OrdinalIgnoreCase) ||
                       (b.Aliases is not null && b.Aliases.Any(a => string.Equals(a, target, StringComparison.OrdinalIgnoreCase))))
                   ?? (normTarget.Length > 0
                       ? Pick(b =>
                           string.Equals(NormalizeLabelForMatch(b.Label), normTarget, StringComparison.Ordinal) ||
                           (b.Aliases is not null && b.Aliases.Any(a => string.Equals(NormalizeLabelForMatch(a), normTarget, StringComparison.Ordinal))))
                       : null)
                   ?? (normTarget.Length > 0
                       ? Pick(b =>
                       {
                           var nb = NormalizeLabelForMatch(b.Label);
                           return (!string.IsNullOrWhiteSpace(nb) &&
                                   (nb.Contains(normTarget, StringComparison.Ordinal) ||
                                    normTarget.Contains(nb, StringComparison.Ordinal))) ||
                                  (b.Aliases is not null && b.Aliases.Any(a =>
                                  {
                                      var na = NormalizeLabelForMatch(a);
                                      return !string.IsNullOrWhiteSpace(na) &&
                                             (na.Contains(normTarget, StringComparison.Ordinal) ||
                                              normTarget.Contains(na, StringComparison.Ordinal));
                                  }));
                       })
                       : null)
                   ?? (compactTarget.Length >= 4
                       ? Pick(b =>
                       {
                           var cb = NormalizeLabelCompact(b.Label);
                           return (cb.Length >= 4 &&
                                   (string.Equals(cb, compactTarget, StringComparison.Ordinal) ||
                                    cb.Contains(compactTarget, StringComparison.Ordinal) ||
                                    compactTarget.Contains(cb, StringComparison.Ordinal))) ||
                                  (b.Aliases is not null && b.Aliases.Any(a =>
                                  {
                                      var ca = NormalizeLabelCompact(a);
                                      return ca.Length >= 4 &&
                                             (string.Equals(ca, compactTarget, StringComparison.Ordinal) ||
                                              ca.Contains(compactTarget, StringComparison.Ordinal) ||
                                              compactTarget.Contains(ca, StringComparison.Ordinal));
                                  }));
                       })
                       : null);
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.DiagramExplore
{
    public sealed class DiagramExploreSpecDescriptor : IContentSpecDescriptor
    {
        public static DiagramExploreSpecDescriptor Instance { get; } = new();

        public string Topic => "diagram-explore";
        public string Category => "block";
        public string DisplayName => "Interactive Diagram";
        public ArticleBlockKind? BlockKind => ArticleBlockKind.DiagramExplore;

        public void CollectBlockAssets(ArticleBlock block, List<string> assets)
        {
            if (!string.IsNullOrWhiteSpace(block.ImagePath))
                assets.Add(block.ImagePath);
            if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) &&
                !string.IsNullOrWhiteSpace(dp?.ImagePath) &&
                !string.Equals(dp.ImagePath, block.ImagePath, StringComparison.OrdinalIgnoreCase))
            {
                assets.Add(dp.ImagePath);
            }
        }

        public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
        {
            if (!PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag) || diag is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(diag.Title)) yield return diag.Title;
            if (!string.IsNullOrWhiteSpace(diag.Caption)) yield return diag.Caption;
            if (diag.Hotspots is not null)
                foreach (var hs in diag.Hotspots)
                {
                    if (!string.IsNullOrWhiteSpace(hs.Label)) yield return hs.Label;
                    if (!string.IsNullOrWhiteSpace(hs.Note)) yield return hs.Note;
                }
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "imagePath"))
                return (false, "Diagram-explore spec requires a non-empty 'imagePath'.");
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "hotspots"))
                return (false, "Diagram-explore spec requires at least one entry in 'hotspots'.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            requiresPlaceholderImage = true;
            return new JsonObject
            {
                ["title"] = "Diagram Explorer",
                ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                ["hotspots"] = new JsonArray(
                    new JsonObject
                    {
                        ["label"] = "Structure A",
                        ["note"] = "Placeholder annotation.",
                        ["rect"] = new JsonArray(0.15, 0.2, 0.25, 0.12)
                    })
            };
        }

        public JsonObject ProjectBlockToDataObject(ArticleBlock block)
        {
            var obj = new JsonObject();
            if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) && dp is not null)
            {
                obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(!string.IsNullOrWhiteSpace(dp.ImagePath) ? dp.ImagePath : block.ImagePath) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(dp.Title)) obj["title"] = dp.Title;
                if (!string.IsNullOrWhiteSpace(dp.Caption)) obj["caption"] = dp.Caption;
                if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt;
                if (!string.IsNullOrWhiteSpace(dp.MasksPath)) obj["masksPath"] = SpecDescriptorHelpers.NormalizeAsset(dp.MasksPath);
                var hotspots = new JsonArray();
                foreach (var hs in dp.Hotspots ?? [])
                {
                    var hsObj = new JsonObject
                    {
                        ["label"] = hs.Label,
                        ["note"] = hs.Note
                    };
                    if (string.IsNullOrWhiteSpace(dp.MasksPath))
                    {
                        if (hs.Rect is { Count: 4 })
                            hsObj["rect"] = new JsonArray(hs.Rect[0], hs.Rect[1], hs.Rect[2], hs.Rect[3]);
                        if (hs.Rects is { Count: > 1 })
                        {
                            var rectsArr = new JsonArray();
                            foreach (var r in hs.Rects)
                                if (r is { Count: 4 })
                                    rectsArr.Add(new JsonArray(r[0], r[1], r[2], r[3]));
                            if (rectsArr.Count > 1)
                                hsObj["rects"] = rectsArr;
                        }
                    }
                    else if (hs.Masks is { Count: > 0 })
                    {
                        hsObj["masks"] = new JsonArray(hs.Masks.Select(m => (JsonNode)m).ToArray());
                    }
                    hotspots.Add(hsObj);
                }
                obj["hotspots"] = hotspots;
            }
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<DiagramExplorePayload>(payloadJson, out var parsedDiag) &&
            parsedDiag is not null &&
            !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) &&
            isSafeRelativeAssetPath(parsedDiag.ImagePath) &&
            parsedDiag.Hotspots is { Count: > 0 } &&
            parsedDiag.Hotspots.All(h =>
                h is not null &&
                !string.IsNullOrWhiteSpace(h.Label) &&
                !string.IsNullOrWhiteSpace(h.Note) &&
                PayloadRules.HasValidDiagramHotspotBounds(h));
    }
}
