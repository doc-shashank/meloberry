using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal static class SessionIrJsonReader
{
    public static async Task<string?> ReadConfinedBodyFileAsync(
        string rawBodyFile,
        string baseDir,
        string path,
        string compId,
        string specId,
        List<SessionIrValidationIssue> issues,
        CancellationToken ct)
    {
        if (!PathConfinement.TryResolveInside(baseDir, rawBodyFile, out var fullPath))
        {
            issues.Add(new(path, "Draft.InvalidPath", $"bodyFile '{rawBodyFile}' must be relative and stay inside the workspace directory.", null, compId, specId));
            return null;
        }
        var ext = Path.GetExtension(fullPath);
        if (!string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new(path, "Draft.InvalidExtension", $"bodyFile '{rawBodyFile}' must be a .md or .markdown file.", null, compId, specId));
            return null;
        }
        if (!File.Exists(fullPath))
        {
            issues.Add(new(path, "Draft.FileNotFound", $"Referenced bodyFile '{rawBodyFile}' was not found.", null, compId, specId));
            return null;
        }
        return (await File.ReadAllTextAsync(fullPath, ct)).TrimStart('\uFEFF');
    }

    public static double[]? ReadNormalizedRect(
        JsonElement obj,
        string parentPath,
        List<SessionIrValidationIssue> issues,
        string compId,
        string specId)
    {
        var rectPath = $"{parentPath}.rect";
        if (!obj.TryGetProperty("rect", out var rectEl) || rectEl.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new(rectPath, "Json.InvalidSpec", $"Missing required 'rect: [x, y, w, h]' at '{parentPath}'.",
                "Use normalized 0..1 image fractions [x, y, w, h] where 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.", compId, specId));
            return null;
        }

        var vals = new List<double>(4);
        foreach (var item in rectEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var v) || !double.IsFinite(v))
            {
                issues.Add(new(rectPath, "Json.InvalidSpec", $"Rect at '{rectPath}' must contain 4 finite numbers [x, y, w, h].", null, compId, specId));
                return null;
            }
            vals.Add(v);
        }

        if (vals.Count != 4)
        {
            issues.Add(new(rectPath, "Json.InvalidSpec", $"Rect at '{rectPath}' must contain exactly 4 numbers [x, y, w, h].", null, compId, specId));
            return null;
        }

        if (!PayloadRules.HasValidNormalizedBox(vals[0], vals[1], vals[2], vals[3]))
        {
            issues.Add(new(rectPath, "Json.InvalidSpec",
                $"Rect [{vals[0]}, {vals[1]}, {vals[2]}, {vals[3]}] at '{rectPath}' is out of normalized 0..1 bounds.",
                "Use normalized 0.0–1.0 image fractions (not pixel coordinates) with 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.", compId, specId));
            return null;
        }

        return [vals[0], vals[1], vals[2], vals[3]];
    }

    public static void CheckAllowedKeys(
        JsonElement obj,
        string path,
        HashSet<string> allowed,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, "sourceCitation", StringComparison.Ordinal) &&
                path.EndsWith(".data", StringComparison.Ordinal))
            {
                continue;
            }
            if (!allowed.Contains(prop.Name))
            {
                var suggestion = FindClosestAllowedKey(prop.Name, allowed);
                var hint = suggestion is not null ? $"Did you mean '{suggestion}'?" : null;
                issues.Add(new($"{path}.{prop.Name}", "Json.UnknownProperty",
                    $"Unknown property '{prop.Name}' at '{path}'. Allowed properties: {string.Join(", ", allowed.OrderBy(k => k, StringComparer.Ordinal))}.",
                    hint, compId, specId));
            }
        }
    }

    internal static string? FindClosestAllowedKey(string unknownKey, IEnumerable<string> allowedKeys)
    {
        if (string.IsNullOrWhiteSpace(unknownKey))
            return null;

        var needle = unknownKey.Trim();
        string? best = null;
        int bestDist = int.MaxValue;

        foreach (var candidate in allowedKeys)
        {
            if (string.Equals(needle, candidate, StringComparison.OrdinalIgnoreCase))
                return candidate;

            int dist = ComputeLevenshteinDistance(needle.ToLowerInvariant(), candidate.ToLowerInvariant());
            if (dist < bestDist)
            {
                bestDist = dist;
                best = candidate;
            }
        }

        if (best is null)
            return null;

        int maxLen = Math.Max(needle.Length, best.Length);
        int threshold = maxLen <= 4 ? 1 : (maxLen <= 7 ? 2 : 3);
        if (bestDist <= threshold)
            return best;

        // Also catch common prefix/substring typos (e.g. "explanationText" -> "explanation", "imgPath" -> "imagePath")
        if (needle.Length >= 4 &&
            (needle.Contains(best, StringComparison.OrdinalIgnoreCase) ||
             best.Contains(needle, StringComparison.OrdinalIgnoreCase)))
        {
            return best;
        }

        return null;
    }

    private static int ComputeLevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    public static string? GetRequiredString(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId,
        string missingMessage)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            issues.Add(new($"{path}.{name}", "Json.MissingField", missingMessage, null, compId, specId));
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string (got {el.ValueKind}).", null, compId, specId));
            return null;
        }
        var val = el.GetString();
        if (string.IsNullOrWhiteSpace(val))
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidSpec", missingMessage, null, compId, specId));
            return null;
        }
        return val.Trim();
    }

    public static string? GetOptionalString(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.String)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string (got {el.ValueKind}).", null, compId, specId));
            return null;
        }
        var val = el.GetString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    public static bool? GetOptionalBool(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return el.GetBoolean();
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a boolean (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    public static int? GetOptionalInt(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an integer.", null, compId, specId));
        return null;
    }

    public static double? GetRequiredDouble(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId,
        string missingMessage)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            issues.Add(new($"{path}.{name}", "Json.MissingField", missingMessage, null, compId, specId));
            return null;
        }
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) && double.IsFinite(val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a finite number (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    public static double? GetOptionalDouble(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) && double.IsFinite(val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a finite number (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    public static List<string>? GetOptionalStringArray(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string array.", null, compId, specId));
            return null;
        }
        var list = new List<string>();
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                issues.Add(new($"{path}.{name}[{idx}]", "Json.InvalidType", $"Element '{path}.{name}[{idx}]' must be a string.", null, compId, specId));
            else
                list.Add(item.GetString()?.Trim() ?? string.Empty);
            idx++;
        }
        return list;
    }

    public static List<int>? GetOptionalIntArray(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an integer array.", null, compId, specId));
            return null;
        }
        var list = new List<int>();
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var val))
                issues.Add(new($"{path}.{name}[{idx}]", "Json.InvalidType", $"Element '{path}.{name}[{idx}]' must be an integer.", null, compId, specId));
            else
                list.Add(val);
            idx++;
        }
        return list;
    }

    public static List<IReadOnlyList<string>>? GetOptionalStringMatrix(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an array of string arrays.", null, compId, specId));
            return null;
        }
        var matrix = new List<IReadOnlyList<string>>();
        int rIdx = 0;
        foreach (var rowEl in el.EnumerateArray())
        {
            if (rowEl.ValueKind != JsonValueKind.Array)
            {
                issues.Add(new($"{path}.{name}[{rIdx}]", "Json.InvalidType", $"Row '{path}.{name}[{rIdx}]' must be a string array.", null, compId, specId));
                rIdx++;
                continue;
            }
            var row = new List<string>();
            int cIdx = 0;
            foreach (var cellEl in rowEl.EnumerateArray())
            {
                if (cellEl.ValueKind != JsonValueKind.String)
                    issues.Add(new($"{path}.{name}[{rIdx}][{cIdx}]", "Json.InvalidType", $"Cell '{path}.{name}[{rIdx}][{cIdx}]' must be a string.", null, compId, specId));
                else
                    row.Add(cellEl.GetString() ?? string.Empty);
                cIdx++;
            }
            matrix.Add(row);
            rIdx++;
        }
        return matrix;
    }

    public static Dictionary<string, string>? GetOptionalLayoutOverrides(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a JSON object of string values.", null, compId, specId));
            return null;
        }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in el.EnumerateObject())
        {
            if (kv.Value.ValueKind != JsonValueKind.String)
                issues.Add(new($"{path}.{name}.{kv.Name}", "Json.InvalidType", $"Layout override '{kv.Name}' must be a string.", null, compId, specId));
            else
                map[kv.Name] = kv.Value.GetString() ?? string.Empty;
        }
        return map;
    }
}
