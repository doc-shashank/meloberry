using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed class SpecPatchContext(
    Func<JsonNode?, string, bool, string, bool, CancellationToken, Task<Result<string?>>> copyPatchedImageAsync,
    Func<string?, CancellationToken, Task<Result<string?>>> copyRawImagePathAsync,
    Func<string, string, string, JsonArray, CancellationToken, Task<Result<List<CaseSubQuestion>>>> materializeCaseSubQuestionsAsync)
{
    public Task<Result<string?>> CopyPatchedImageAsync(
        JsonNode? imgNode,
        string path,
        bool allowNull,
        string invalidMsg,
        CancellationToken ct,
        bool treatWhitespaceAsNull = true) =>
        copyPatchedImageAsync(imgNode, path, allowNull, invalidMsg, treatWhitespaceAsNull, ct);

    public Task<Result<string?>> CopyRawImagePathAsync(string? rawImagePath, CancellationToken ct) =>
        copyRawImagePathAsync(rawImagePath, ct);

    public Task<Result<List<CaseSubQuestion>>> MaterializeCaseSubQuestionsAsync(
        string parentQuestionId,
        string containerId,
        string stem,
        JsonArray questionsArray,
        CancellationToken ct) =>
        materializeCaseSubQuestionsAsync(parentQuestionId, containerId, stem, questionsArray, ct);
}

internal static class SpecPatchHelpers
{
    public static readonly IReadOnlySet<string> EmptyFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static bool TryParseBoolSetValue(string rawVal, out JsonNode? parsedValue)
    {
        var trimmed = rawVal.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            parsedValue = JsonValue.Create(true);
            return true;
        }
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            parsedValue = JsonValue.Create(false);
            return true;
        }
        parsedValue = JsonValue.Create(rawVal);
        return true;
    }

    public static readonly JsonSerializerOptions OptionReadOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static bool TryGetProp(JsonObject obj, string name, out JsonNode? value)
    {
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    public static bool TryReadNullableString(JsonObject obj, string key, out string? value, out Error? err)
    {
        value = null;
        err = null;
        if (!TryGetProp(obj, key, out var node))
            return false;
        if (node is null)
            return true;
        if (node.GetValueKind() != JsonValueKind.String)
        {
            err = new Error("Patch.InvalidValue", $"'{key}' must be a string or null.", ErrorType.Validation, Path: key);
            return false;
        }
        var s = node.GetValue<string>();
        value = string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        return true;
    }

    public static bool TryReadRequiredString(JsonObject obj, string key, out string value, out Error? err, bool trim = true)
    {
        value = string.Empty;
        err = null;
        if (!TryGetProp(obj, key, out var node))
            return false;
        if (node is null || node.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(node.GetValue<string>()))
        {
            err = new Error("Patch.InvalidValue", $"'{key}' must be a non-empty string.", ErrorType.Validation, Path: key);
            return false;
        }
        value = trim ? node.GetValue<string>().Trim() : node.GetValue<string>();
        return true;
    }

    public static bool TryReadBool(JsonObject obj, string key, out bool value, out Error? err)
    {
        value = false;
        err = null;
        if (!TryGetProp(obj, key, out var node))
            return false;
        if (node is null || node.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
        {
            err = new Error("Patch.InvalidValue", $"'{key}' must be a boolean.", ErrorType.Validation, Path: key);
            return false;
        }
        value = node.GetValue<bool>();
        return true;
    }

    public static bool TryReadDouble(JsonObject obj, string key, out double value, out Error? err)
    {
        value = 0;
        err = null;
        if (!TryGetProp(obj, key, out var node))
            return false;
        if (node is null || node.GetValueKind() != JsonValueKind.Number || !double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            err = new Error("Patch.InvalidValue", $"'{key}' must be a finite number.", ErrorType.Validation, Path: key);
            return false;
        }
        return true;
    }

    public static bool TryReadStringArray(
        JsonObject obj,
        string key,
        bool allowNull,
        bool allowEmpty,
        out List<string>? values,
        out Error? err)
    {
        values = null;
        err = null;
        if (!TryGetProp(obj, key, out var node))
            return false;
        if (node is null)
        {
            if (allowNull) return true;
            err = new Error("Patch.InvalidValue", $"'{key}' must be an array of strings.", ErrorType.Validation, Path: key);
            return false;
        }
        if (node is not JsonArray arr)
        {
            err = new Error("Patch.InvalidValue", $"'{key}' must be an array of strings.", ErrorType.Validation, Path: key);
            return false;
        }
        var list = new List<string>(arr.Count);
        foreach (var item in arr)
        {
            if (item is null || item.GetValueKind() != JsonValueKind.String)
            {
                err = new Error("Patch.InvalidValue", $"'{key}' entries must be strings.", ErrorType.Validation, Path: key);
                return false;
            }
            list.Add(item.GetValue<string>().Trim());
        }
        if (!allowEmpty && list.Count == 0)
        {
            err = new Error("Patch.InvalidValue", $"'{key}' cannot be empty.", ErrorType.Validation, Path: key);
            return false;
        }
        values = list;
        return true;
    }

    public static Result<(double X, double Y, double W, double H)> ReadNormalizedRect(JsonObject obj, string path)
    {
        if (TryGetProp(obj, "rect", out var rectNode) && rectNode is not null)
        {
            if (rectNode is not JsonArray arr || arr.Count != 4)
                return new Error("Patch.InvalidValue", $"'{path}.rect' must be a 4-number array [x, y, w, h].", ErrorType.Validation, Path: path);
            var nums = new double[4];
            for (int i = 0; i < 4; i++)
            {
                if (arr[i] is null || arr[i]!.GetValueKind() != JsonValueKind.Number || !double.TryParse(arr[i]!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i]))
                    return new Error("Patch.InvalidValue", $"'{path}.rect' entries must be numbers.", ErrorType.Validation, Path: path);
            }
            return (nums[0], nums[1], nums[2], nums[3]);
        }

        if (!TryReadDouble(obj, "x", out var x, out var ex))
            return ex ?? new Error("Patch.InvalidValue", $"'{path}' must specify rect:[x,y,w,h] or x,y,w,h.", ErrorType.Validation, Path: path);
        if (!TryReadDouble(obj, "y", out var y, out var ey))
            return ey ?? new Error("Patch.InvalidValue", $"'{path}' must specify rect:[x,y,w,h] or x,y,w,h.", ErrorType.Validation, Path: path);
        if (!TryReadDouble(obj, "w", out var w, out var ew))
            return ew ?? new Error("Patch.InvalidValue", $"'{path}' must specify rect:[x,y,w,h] or x,y,w,h.", ErrorType.Validation, Path: path);
        if (!TryReadDouble(obj, "h", out var h, out var eh))
            return eh ?? new Error("Patch.InvalidValue", $"'{path}' must specify rect:[x,y,w,h] or x,y,w,h.", ErrorType.Validation, Path: path);

        return (x, y, w, h);
    }

    public static Result PatchTableGridFields(
        JsonObject patch,
        int minHeaders,
        string ownerLabel,
        ref IReadOnlyList<string> headers,
        ref IReadOnlyList<string> alignments,
        ref IReadOnlyList<IReadOnlyList<string>> rows,
        out bool recomputeSpecial)
    {
        recomputeSpecial = false;
        if (TryGetProp(patch, "headers", out var hdrNode))
        {
            if (hdrNode is not JsonArray hdrArr || hdrArr.Count < minHeaders)
                return new Error("Patch.InvalidValue", minHeaders == 1 ? "'headers' must be a non-empty array of strings." : $"'headers' must be an array of at least {minHeaders} column strings.", ErrorType.Validation, Path: "headers");
            var parsed = new List<string>(hdrArr.Count);
            foreach (var item in hdrArr)
            {
                if (item is null || item.GetValueKind() != JsonValueKind.String)
                    return new Error("Patch.InvalidValue", "'headers' entries must be strings.", ErrorType.Validation, Path: "headers");
                parsed.Add(item.GetValue<string>());
            }
            if (parsed.All(string.IsNullOrWhiteSpace))
                return new Error("Patch.InvalidValue", "'headers' must contain at least one non-whitespace column label.", ErrorType.Validation, Path: "headers");
            headers = parsed;
            if (!TryGetProp(patch, "alignments", out _) && alignments.Count != headers.Count)
                alignments = Enumerable.Repeat("left", headers.Count).ToList();
            recomputeSpecial = true;
        }
        if (TryGetProp(patch, "alignments", out var alignNode))
        {
            if (alignNode is not JsonArray alignArr)
                return new Error("Patch.InvalidValue", "'alignments' must be an array of 'left', 'center', or 'right'.", ErrorType.Validation, Path: "alignments");
            var parsed = new List<string>(alignArr.Count);
            foreach (var item in alignArr)
            {
                if (item is null || item.GetValueKind() != JsonValueKind.String)
                    return new Error("Patch.InvalidValue", "'alignments' entries must be strings.", ErrorType.Validation, Path: "alignments");
                var val = item.GetValue<string>().Trim().ToLowerInvariant();
                if (val is not ("left" or "center" or "right"))
                    return new Error("Patch.InvalidValue", $"Invalid alignment '{val}'. Use 'left', 'center', or 'right'.", ErrorType.Validation, Path: "alignments");
                parsed.Add(val);
            }
            if (parsed.Count != headers.Count)
                return new Error("Patch.InvalidValue", $"'alignments' length ({parsed.Count}) must match 'headers' length ({headers.Count}).", ErrorType.Validation, Path: "alignments");
            alignments = parsed;
        }
        if (TryGetProp(patch, "rows", out var rowsNode))
        {
            if (rowsNode is not JsonArray rowsArr || rowsArr.Count == 0)
                return new Error("Patch.InvalidValue", "'rows' must be a non-empty array of string arrays.", ErrorType.Validation, Path: "rows");
            var parsedRows = new List<IReadOnlyList<string>>(rowsArr.Count);
            foreach (var rItem in rowsArr)
            {
                if (rItem is not JsonArray cellArr)
                    return new Error("Patch.InvalidValue", "Each row in 'rows' must be an array of strings.", ErrorType.Validation, Path: "rows");
                var row = new List<string>(cellArr.Count);
                foreach (var cItem in cellArr)
                {
                    if (cItem is null || cItem.GetValueKind() != JsonValueKind.String)
                        return new Error("Patch.InvalidValue", $"{ownerLabel} cell values must be strings.", ErrorType.Validation, Path: "rows");
                    row.Add(cItem.GetValue<string>());
                }
                parsedRows.Add(row);
            }
            rows = parsedRows;
            recomputeSpecial = true;
        }
        return Result.Success();
    }
}
