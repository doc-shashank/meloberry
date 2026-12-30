using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using static Meloberry.Infrastructure.ContentSpecs.Parsers.SessionIrJsonReader;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal sealed class TextSpecIrParser : IArticleSpecIrParser
{
    public static TextSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "text" };

    public string Topic => "text";

    public void Parse(ArticleSpecParseContext ctx)
    {
        string? inlineText = null;
        if (ctx.Data is { ValueKind: JsonValueKind.Object } d)
        {
            CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            inlineText = GetOptionalString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        }
        if (ctx.LoadedBody is not null && inlineText is not null)
        {
            ctx.Issues.Add(new(ctx.SpecPath, "Json.ConflictingContent", "Text spec cannot specify both 'bodyFile' and 'data.text'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var finalText = ctx.LoadedBody ?? inlineText;
        if (string.IsNullOrWhiteSpace(finalText))
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.text", "Json.InvalidSpec", "Text spec requires non-empty prose via 'data.text' or 'bodyFile'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        ctx.Blocks.Add(new DeclarativeArticleBlockSpec("text", finalText, null, ctx.RefKey));
    }
}

internal sealed class ImageSpecIrParser : IArticleSpecIrParser
{
    public static ImageSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "imagePath", "caption", "alt" };

    public string Topic => "image";

    public void Parse(ArticleSpecParseContext ctx)
    {
        var d = ctx.Data!.Value;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetRequiredString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Image spec requires 'imagePath'.");
        var caption = GetOptionalString(d, "caption", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var alt = GetOptionalString(d, "alt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (imgPath is not null)
            ctx.Blocks.Add(new DeclarativeArticleBlockSpec("image", null, imgPath, ctx.RefKey, caption, alt));
    }
}

internal sealed class CalloutSpecIrParser : IArticleSpecIrParser
{
    public static CalloutSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "tone", "title", "text" };

    public string Topic => "callout";

    public void Parse(ArticleSpecParseContext ctx)
    {
        string? tone = null, title = null, inlineText = null;
        if (ctx.Data is { ValueKind: JsonValueKind.Object } d)
        {
            CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            tone = GetOptionalString(d, "tone", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            inlineText = GetOptionalString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        }
        if (ctx.LoadedBody is not null && inlineText is not null)
        {
            ctx.Issues.Add(new(ctx.SpecPath, "Json.ConflictingContent", "Callout spec cannot specify both 'bodyFile' and 'data.text'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        if (tone is not null && !ArticleBlock.TryParseCalloutTone(tone, out _))
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.tone", "Json.InvalidSpec", $"Invalid callout tone '{tone}'. Use 'pearl', 'clinical', or 'warning'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var finalText = ctx.LoadedBody ?? inlineText;
        if (string.IsNullOrWhiteSpace(finalText))
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.text", "Json.InvalidSpec", "Callout spec requires non-empty text via 'data.text' or 'bodyFile'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        ctx.Blocks.Add(new DeclarativeArticleBlockSpec("callout", finalText, null, ctx.RefKey, Tone: tone ?? "pearl", Title: title));
    }
}

internal sealed class TableSpecIrParser : IArticleSpecIrParser
{
    public static TableSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "title", "caption", "stickyFirstCol", "hideableCols", "headers", "alignments", "rows", "footnote" };

    public string Topic => "table";

    public void Parse(ArticleSpecParseContext ctx)
    {
        string? title = null, caption = null, footnote = null;
        bool stickyFirstCol = false;
        List<int> hideableCols = [];
        List<string>? headers = null, alignments = null;
        List<IReadOnlyList<string>>? rows = null;

        if (ctx.Data is { ValueKind: JsonValueKind.Object } d)
        {
            CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            caption = GetOptionalString(d, "caption", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            footnote = GetOptionalString(d, "footnote", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            stickyFirstCol = GetOptionalBool(d, "stickyFirstCol", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
            hideableCols = GetOptionalIntArray(d, "hideableCols", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
            headers = GetOptionalStringArray(d, "headers", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            alignments = GetOptionalStringArray(d, "alignments", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            rows = GetOptionalStringMatrix(d, "rows", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        }

        if (ctx.LoadedBody is not null)
        {
            if (headers is not null || rows is not null)
            {
                ctx.Issues.Add(new(ctx.SpecPath, "Json.ConflictingContent", "Table spec cannot specify both 'bodyFile' and inline 'headers'/'rows'.", null, ctx.CompId, ctx.SpecId));
                return;
            }
            var tblRes = PayloadRules.ParseMarkdownTable(ctx.LoadedBody);
            if (!tblRes.IsSuccess)
            {
                ctx.Issues.Add(new($"{ctx.SpecPath}.bodyFile", tblRes.Error!.Code, tblRes.Error.Description, tblRes.Error.Hint, ctx.CompId, ctx.SpecId));
                return;
            }
            headers = tblRes.Value.Headers.ToList();
            alignments = tblRes.Value.Alignments.ToList();
            rows = tblRes.Value.Rows.ToList();
        }
        else
        {
            if (headers is null || headers.Count == 0)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.headers", "Json.InvalidSpec", "Table spec requires a non-empty 'headers' array (or 'bodyFile').", null, ctx.CompId, ctx.SpecId));
                return;
            }
            if (rows is null || rows.Count == 0)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.rows", "Json.InvalidSpec", "Table spec requires a non-empty 'rows' matrix (or 'bodyFile').", null, ctx.CompId, ctx.SpecId));
                return;
            }
            alignments ??= Enumerable.Repeat("left", headers.Count).ToList();
        }

        var payload = new TableBlockPayload(title, caption, stickyFirstCol, hideableCols, headers, alignments, rows, footnote);
        ctx.Blocks.Add(new DeclarativeArticleBlockSpec("table", null, null, ctx.RefKey, Title: title, PayloadJson: PayloadCodec.Serialize(payload)));
    }
}

internal sealed class DiagramExploreSpecIrParser : IArticleSpecIrParser
{
    public static DiagramExploreSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "imagePath", "title", "caption", "alt", "masksPath", "hotspots" };
    private static readonly HashSet<string> HotspotKeys = new(StringComparer.Ordinal) { "label", "note", "rect", "rects", "masks" };

    public string Topic => "diagram-explore";

    public void Parse(ArticleSpecParseContext ctx)
    {
        var d = ctx.Data!.Value;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetRequiredString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Diagram-explore spec requires 'imagePath'.");
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var caption = GetOptionalString(d, "caption", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var alt = GetOptionalString(d, "alt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var masksPath = GetOptionalString(d, "masksPath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);

        var hotspots = new List<DiagramHotspot>();
        if (!d.TryGetProperty("hotspots", out var hsArr) || hsArr.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.hotspots", "Json.InvalidSpec", "Diagram-explore spec requires a 'hotspots' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }

        int hIdx = 0;
        foreach (var hsEl in hsArr.EnumerateArray())
        {
            var hsPath = $"{ctx.DataPath}.hotspots[{hIdx}]";
            if (hsEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(hsPath, "Json.InvalidSpec", "Hotspot entry must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                hIdx++;
                continue;
            }
            CheckAllowedKeys(hsEl, hsPath, HotspotKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var label = GetRequiredString(hsEl, "label", hsPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Hotspot requires 'label'.");
            var note = GetRequiredString(hsEl, "note", hsPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Hotspot requires 'note'.");
            bool hasRect = hsEl.TryGetProperty("rect", out var rectEl) && rectEl.ValueKind != JsonValueKind.Null;
            bool hasRects = hsEl.TryGetProperty("rects", out var rectsEl) && rectsEl.ValueKind != JsonValueKind.Null;
            var masks = GetOptionalStringArray(hsEl, "masks", hsPath, ctx.Issues, ctx.CompId, ctx.SpecId);

            double[] rect = [0, 0, 0, 0];
            IReadOnlyList<IReadOnlyList<double>>? rects = null;
            if (masksPath is not null && (hasRect || hasRects))
            {
                ctx.Issues.Add(new($"{hsPath}.rect", "Json.InvalidSpec", $"Hotspot '{label}' cannot specify both 'masksPath' and inline 'rect'/'rects'.", null, ctx.CompId, ctx.SpecId));
            }
            else if (masksPath is null)
            {
                if (masks is { Count: > 0 })
                    ctx.Issues.Add(new($"{hsPath}.masks", "Json.InvalidSpec", $"Hotspot '{label}' cannot specify 'masks' without 'masksPath'.", null, ctx.CompId, ctx.SpecId));
                if (hasRects)
                {
                    var parsedRects = RelabelSpecIrParser.ReadNormalizedRectsArray(rectsEl, $"{hsPath}.rects", ctx.Issues, ctx.CompId, ctx.SpecId);
                    if (parsedRects.Count > 0)
                    {
                        rect = parsedRects[0];
                        if (parsedRects.Count > 1)
                            rects = parsedRects.Select(r => (IReadOnlyList<double>)r).ToList();
                    }
                }
                else
                {
                    var parsedRect = ReadNormalizedRect(hsEl, hsPath, ctx.Issues, ctx.CompId, ctx.SpecId);
                    if (parsedRect is not null) rect = parsedRect;
                }
            }

            hotspots.Add(new DiagramHotspot(hIdx, label ?? string.Empty, note ?? string.Empty, rect, rects, masks));
            hIdx++;
        }

        var payload = new DiagramExplorePayload(imgPath ?? string.Empty, title, caption, hotspots, masksPath);
        ctx.Blocks.Add(new DeclarativeArticleBlockSpec("diagram-explore", null, imgPath, ctx.RefKey, caption, alt, null, title, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class RevealSpecIrParser : IArticleSpecIrParser
{
    public static RevealSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "showFirst", "steps" };
    private static readonly HashSet<string> StepKeys = new(StringComparer.Ordinal) { "heading", "body" };

    public string Topic => "reveal";

    public void Parse(ArticleSpecParseContext ctx)
    {
        var d = ctx.Data!.Value;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var showFirst = GetOptionalBool(d, "showFirst", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        if (!d.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.steps", "Json.InvalidSpec", "Reveal spec requires a 'steps' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var steps = new List<RevealStep>();
        int stIdx = 0;
        foreach (var stEl in stepsEl.EnumerateArray())
        {
            var stPath = $"{ctx.DataPath}.steps[{stIdx}]";
            if (stEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(stPath, "Json.InvalidSpec", "Reveal step must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                stIdx++;
                continue;
            }
            CheckAllowedKeys(stEl, stPath, StepKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var heading = GetRequiredString(stEl, "heading", stPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Reveal step requires 'heading'.");
            var body = GetRequiredString(stEl, "body", stPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Reveal step requires 'body'.");
            steps.Add(new RevealStep(stIdx, heading ?? string.Empty, body ?? string.Empty));
            stIdx++;
        }
        var payload = new RevealBlockPayload(title, showFirst, steps);
        ctx.Blocks.Add(new DeclarativeArticleBlockSpec("reveal", null, null, ctx.RefKey, Title: title, PayloadJson: PayloadCodec.Serialize(payload)));
    }
}

internal sealed class LinkSpecIrParser : IArticleSpecIrParser
{
    public static LinkSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "id", "title", "text", "imagePath" };

    public string Topic => "link";

    public void Parse(ArticleSpecParseContext ctx)
    {
        if (ctx.Data is not { ValueKind: JsonValueKind.Object } d)
        {
            ctx.Issues.Add(new(ctx.DataPath, "Json.InvalidSpec", "Link spec requires a 'data' object with 'id'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var rawId = GetRequiredString(d, "id", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Link spec requires 'data.id'.");
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var inlineText = GetOptionalString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (ctx.LoadedBody is not null && inlineText is not null)
        {
            ctx.Issues.Add(new(ctx.SpecPath, "Json.ConflictingContent", "Link spec cannot specify both 'bodyFile' and 'data.text'.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var finalText = ctx.LoadedBody ?? inlineText;
        if (rawId is not null)
        {
            var idRes = ArticleLinkRules.ValidateAndNormalizeCardId(rawId);
            if (!idRes.IsSuccess)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.id", idRes.Error!.Code, idRes.Error.Description, idRes.Error.Hint, ctx.CompId, ctx.SpecId));
                return;
            }
            if (string.IsNullOrWhiteSpace(finalText) && string.IsNullOrWhiteSpace(imgPath))
            {
                ctx.Issues.Add(new(ctx.DataPath, "Json.InvalidSpec", $"Link card '{idRes.Value}' requires text (or bodyFile) and/or imagePath.", null, ctx.CompId, ctx.SpecId));
                return;
            }
            ctx.Links.Add(new DeclarativeLinkCardSpec(idRes.Value, title, finalText, imgPath));
        }
    }
}
