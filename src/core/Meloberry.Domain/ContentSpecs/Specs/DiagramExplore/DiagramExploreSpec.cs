using System.Text;
using System.Text.RegularExpressions;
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
        double X,
        double Y,
        double W,
        double H);

    public sealed record DiagramExplorePayload(
        string ImagePath,
        string? Title,
        string? Caption,
        IReadOnlyList<DiagramHotspot> Hotspots,
        string? SourceMasksPath = null);

    public sealed record DiagramHotspotAnnotation(
        string Label,
        string Note);

    public static partial class Phase3PayloadRules
    {
        public const int MaxHotspots = 20;

        [GeneratedRegex(@"^\s*[-*]\s+(.+)$")]
        private static partial Regex BulletLineRegex();

        public static bool HasValidHotspotBounds(DiagramHotspot h) =>
            Phase2PayloadRules.HasValidNormalizedBox(h.X, h.Y, h.W, h.H);

        public static bool HasValidHotspotBounds(double x, double y, double w, double h) =>
            Phase2PayloadRules.HasValidNormalizedBox(x, y, w, h);

        public static Result<IReadOnlyList<DiagramHotspotAnnotation>> ParseDiagramHotspotAnnotations(string? rawBody)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return new Error("DiagramExplore.EmptyHotspots", "Diagram Explorer hotspot list cannot be empty.", ErrorType.Validation);

            var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var list = new List<DiagramHotspotAnnotation>();
            string? curLabel = null;
            var curNote = new StringBuilder();
            string? activeFence = null;

            void FlushCurrent()
            {
                if (curLabel is null) return;
                list.Add(new DiagramHotspotAnnotation(curLabel.Trim(), curNote.ToString().Trim()));
                curLabel = null;
                curNote.Clear();
            }

            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (MarkdownFenceHelper.TryUpdateFenceState(trimmed, ref activeFence))
                {
                    if (curLabel is null)
                        return new Error("DiagramExplore.InvalidAnnotationLine", "Code fence cannot appear before the first '- Label: Annotation' bullet.", ErrorType.Validation);
                    curNote.Append('\n').Append(rawLine.TrimEnd());
                    continue;
                }

                if (activeFence is null && rawLine.Length > 0 && !char.IsWhiteSpace(rawLine[0]))
                {
                    var bullet = BulletLineRegex().Match(rawLine);
                    if (bullet.Success)
                    {
                        FlushCurrent();
                        var entryText = bullet.Groups[1].Value;
                        int colonIdx = FindFirstUnquotedColon(entryText);
                        if (colonIdx <= 0)
                            return new Error("DiagramExplore.InvalidAnnotationLine", $"Hotspot bullet '{rawLine.Trim()}' must follow '- Label: Annotation Markdown'.", ErrorType.Validation);

                        var label = entryText[..colonIdx].Trim();
                        var notePart = entryText[(colonIdx + 1)..].Trim();
                        if (string.IsNullOrWhiteSpace(label))
                            return new Error("DiagramExplore.EmptyHotspotLabel", "Hotspot annotation label cannot be empty.", ErrorType.Validation);

                        curLabel = label;
                        curNote.Append(notePart);
                        continue;
                    }
                }

                if (activeFence is null && string.IsNullOrWhiteSpace(rawLine))
                {
                    if (curLabel is not null && curNote.Length > 0)
                        curNote.Append('\n');
                    continue;
                }

                if (curLabel is not null)
                {
                    if (curNote.Length > 0) curNote.Append('\n');
                    curNote.Append(activeFence is not null ? rawLine.TrimEnd() : rawLine.Trim());
                    continue;
                }

                return new Error("DiagramExplore.InvalidAnnotationLine", $"Unexpected line '{trimmed}' in :::diagram-explore annotations. Use '- Label: Annotation Markdown'.", ErrorType.Validation);
            }

            FlushCurrent();
            if (list.Count == 0)
                return new Error("DiagramExplore.EmptyHotspots", "Diagram Explorer requires at least one annotated hotspot.", ErrorType.Validation);

            foreach (var item in list)
            {
                if (string.IsNullOrWhiteSpace(item.Note))
                    return new Error("DiagramExplore.EmptyHotspotNote", $"Hotspot '{item.Label}' must have a non-empty annotation note.", ErrorType.Validation);
            }

            return list;
        }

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
                var target = ann.Label.Trim();
                var matched = sidecarBoxes.FirstOrDefault(b =>
                                  string.Equals(b.Label, target, StringComparison.OrdinalIgnoreCase) ||
                                  (b.Aliases is not null && b.Aliases.Any(a => string.Equals(a, target, StringComparison.OrdinalIgnoreCase))))
                              ?? sidecarBoxes.FirstOrDefault(b =>
                                  (!string.IsNullOrWhiteSpace(b.Label) &&
                                   (b.Label.Contains(target, StringComparison.OrdinalIgnoreCase) ||
                                    target.Contains(b.Label, StringComparison.OrdinalIgnoreCase))) ||
                                  (b.Aliases is not null && b.Aliases.Any(a =>
                                      !string.IsNullOrWhiteSpace(a) &&
                                      (a.Contains(target, StringComparison.OrdinalIgnoreCase) ||
                                       target.Contains(a, StringComparison.OrdinalIgnoreCase)))));

                if (matched is null)
                {
                    var available = string.Join(", ", sidecarBoxes.Select(b => $"'{b.Label}'"));
                    return new Error(
                        "DiagramExplore.UnmatchedHotspot",
                        $"Hotspot label '{ann.Label}' did not match any box in masks sidecar. Available labels: {available}.",
                        ErrorType.Validation);
                }

                hotspots.Add(new DiagramHotspot(i, matched.Label, ann.Note, matched.X, matched.Y, matched.W, matched.H));
            }

            return hotspots;
        }

        private static int FindFirstUnquotedColon(string text)
        {
            int i = 0;
            while (i < text.Length)
            {
                if (Phase1PayloadRules.TrySkipInlineCodeSpan(text, i, out int nextCode))
                {
                    i = nextCode;
                    continue;
                }
                if (Phase1PayloadRules.TrySkipMathSpan(text, i, out int nextMath))
                {
                    i = nextMath;
                    continue;
                }
                if (text[i] == ':')
                {
                    if (i + 1 < text.Length && text[i + 1] == ':')
                    {
                        i += 2;
                        continue;
                    }
                    return i;
                }
                i++;
            }
            return -1;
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
        }

        public static string? TryGetPayloadImagePath(ArticleBlock block) =>
            Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) &&
            !string.IsNullOrWhiteSpace(dp?.ImagePath)
                ? dp.ImagePath
                : null;

        public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
        {
            if (!Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag) || diag is null)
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
    }
}
