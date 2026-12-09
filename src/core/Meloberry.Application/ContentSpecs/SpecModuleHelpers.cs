using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

internal static class SpecModuleHelpers
{
    public static readonly TopicFieldSpec RefField =
        new("ref", "string", false, "Optional slug.", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern);

    public static readonly TopicFieldSpec ExplanationField =
        new("explanation", "string", false, "Optional explanation Markdown/KaTeX.");

    public static readonly TopicFieldSpec McqLayoutOverridesField =
        new("layoutOverrides", "object<string,string>", false, "Bounded mcq layout overrides.");

    public static TopicFieldSpec TypeField(string typeName) =>
        new("type", "string", true, $"Must be '{typeName}'.", [typeName]);

    public static TopicFieldSpec KindField(string kindName) =>
        new("kind", "string", true, $"Must be '{kindName}'.", [kindName]);

    public static bool TryDeserializePayload<T>(PayloadQuestion pq, string label, SpecLintContext context, out T payload) where T : class
    {
        if (Phase1PayloadCodec.TryDeserialize<T>(pq.PayloadJson, out var parsed) && parsed is not null)
        {
            payload = parsed;
            return true;
        }
        context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"{label} question has invalid payload JSON.");
        payload = null!;
        return false;
    }

    public static void AddIfNotEmpty(JsonObject obj, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            obj[key] = value;
    }

    public static JsonArray ToStringArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return arr;
    }

    public static JsonArray ToIntArray(IEnumerable<int> values)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return arr;
    }

    public static JsonArray ToStringMatrix(IEnumerable<IReadOnlyList<string>> rows)
    {
        var arr = new JsonArray();
        foreach (var row in rows) arr.Add(ToStringArray(row));
        return arr;
    }

    public static void AppendMarkdownTable(
        StringBuilder sb,
        IReadOnlyList<string> headers,
        IReadOnlyList<string> alignments,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (headers.Count == 0) return;
        sb.AppendLine("| " + string.Join(" | ", headers.Select(EscapeTableCell)) + " |");
        var seps = new string[headers.Count];
        for (int i = 0; i < headers.Count; i++)
        {
            var align = i < alignments.Count ? alignments[i]?.ToLowerInvariant() : null;
            seps[i] = align switch
            {
                "center" => ":---:",
                "right" => "---:",
                _ => "---"
            };
        }
        sb.AppendLine("| " + string.Join(" | ", seps) + " |");
        foreach (var row in rows)
            sb.AppendLine("| " + string.Join(" | ", row.Select(EscapeTableCell)) + " |");
    }

    public static string EscapeTableCell(string? rawCell)
    {
        if (string.IsNullOrEmpty(rawCell)) return string.Empty;
        var text = rawCell.Replace("\r\n", "<br>", StringComparison.Ordinal)
                          .Replace("\r", "<br>", StringComparison.Ordinal)
                          .Replace("\n", "<br>", StringComparison.Ordinal);

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (Phase1PayloadRules.TrySkipInlineCodeSpan(text, i, out int afterCode))
            {
                sb.Append(text, i, afterCode - i);
                i = afterCode;
                continue;
            }
            if (Phase1PayloadRules.TrySkipMathSpan(text, i, out int afterMath))
            {
                sb.Append(text, i, afterMath - i);
                i = afterMath;
                continue;
            }
            if (i + 1 < text.Length && text[i] == '{' && text[i + 1] == '{')
            {
                int close = text.IndexOf("}}", i + 2, StringComparison.Ordinal);
                if (close > i)
                {
                    sb.Append(text, i, (close + 2) - i);
                    i = close + 2;
                    continue;
                }
            }
            if (text[i] == '|' && !Phase1PayloadRules.IsEscaped(text, i))
            {
                sb.Append(@"\|");
                i++;
                continue;
            }
            sb.Append(text[i++]);
        }
        return sb.ToString();
    }

    public static void AppendExplanationAndLayout(
        StringBuilder sb,
        string? explanation,
        IReadOnlyDictionary<string, string>? overrides,
        string fence)
    {
        if (!string.IsNullOrWhiteSpace(explanation))
        {
            sb.AppendLine($"{fence}explanation");
            sb.AppendLine(explanation.Trim());
        }
        AppendLayoutSubSection(sb, overrides, fence);
    }

    public static void AppendLayoutSubSection(StringBuilder sb, IReadOnlyDictionary<string, string>? overrides, string fence)
    {
        if (overrides is not { Count: > 0 }) return;
        sb.AppendLine($"{fence}layout");
        foreach (var kv in overrides)
            sb.AppendLine($"{kv.Key}: {YamlQuote(kv.Value)}");
    }

    public static void AppendYamlField(StringBuilder sb, string indent, string key, string value)
    {
        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (!normalized.Contains('\n'))
        {
            sb.AppendLine($"{indent}{key}: {YamlQuote(normalized)}");
            return;
        }

        sb.AppendLine($"{indent}{key}: |");
        foreach (var line in normalized.Split('\n'))
            sb.AppendLine($"{indent}  {line}");
    }

    public static string YamlQuote(string value) => MarkdownSmartWrapper.YamlQuote(value);
    public static string EscapeAttr(string value) => MarkdownSmartWrapper.EscapeAttr(value);
}
