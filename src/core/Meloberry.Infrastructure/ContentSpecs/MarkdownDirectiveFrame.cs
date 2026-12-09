using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.ContentSpecs;

internal sealed record ParsedDirectiveBody(
    string MainBody,
    Dictionary<string, string> SubSections);

internal static partial class MarkdownDirectiveFrame
{
    public static readonly HashSet<string> EmptySubSections = new(StringComparer.OrdinalIgnoreCase);

    public static readonly HashSet<string> AllowedTableSubSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "footnote"
    };

    public static readonly HashSet<string> AllowedFlashcardSubSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "front", "back", "layout"
    };

    public static readonly HashSet<string> AllowedExplanationLayoutSubSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "explanation", "layout"
    };

    [GeneratedRegex(@"^:::\s*(?<name>[a-zA-Z_][a-zA-Z0-9_-]*)(?<rest>.*)$", RegexOptions.Compiled)]
    public static partial Regex DirectiveOpenFenceRegex();

    [GeneratedRegex(@"^:::\s*(?<section>[a-zA-Z_][a-zA-Z0-9_-]*)\s*$", RegexOptions.Compiled)]
    public static partial Regex DirectiveSubSectionRegex();

    [GeneratedRegex(@"^::::\s*(?<name>[a-zA-Z_][a-zA-Z0-9_-]*)(?<rest>.*)$", RegexOptions.Compiled)]
    public static partial Regex QuadDirectiveOpenRegex();

    [GeneratedRegex(@"^::::\s*(?<section>[a-zA-Z_][a-zA-Z0-9_-]*)\s*$", RegexOptions.Compiled)]
    public static partial Regex QuadSubSectionRegex();

    [GeneratedRegex(@"(?<k>[a-zA-Z_][a-zA-Z0-9_-]*)\s*=\s*(?:""(?<dq>(?:\\.|[^""\\])*)""|'(?<sq>(?:\\.|[^'\\])*)'|(?<bare>[^\s}""']+))", RegexOptions.Compiled)]
    private static partial Regex DirectiveAttrPairRegex();

    public static Result<(string Name, Dictionary<string, string> Attrs, string? PositionalArg)> ParseDirectiveHeader(
        string trimmedLine,
        int lineNum,
        string sourceLabel)
    {
        var match = DirectiveOpenFenceRegex().Match(trimmedLine);
        if (!match.Success)
        {
            return new Error(
                "Markdown.InvalidDirectiveAttr",
                $"Malformed directive header at line {lineNum} of '{sourceLabel}': '{trimmedLine}'.",
                ErrorType.Validation,
                Path: $"markdown:{lineNum}");
        }

        var name = match.Groups["name"].Value.Trim();
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rawRest = match.Groups["rest"].Value;
        var restTrimmed = rawRest.Trim();
        string? posArg = null;
        string? rawAttrs = null;

        if (restTrimmed.Length > 0)
        {
            if (restTrimmed[0] == '{')
            {
                char quote = '\0';
                int closeBrace = -1;
                for (int idx = 1; idx < restTrimmed.Length; idx++)
                {
                    char ch = restTrimmed[idx];
                    if (quote != '\0')
                    {
                        if (ch == quote && !Phase1PayloadRules.IsEscaped(restTrimmed, idx))
                            quote = '\0';
                    }
                    else if (ch is '"' or '\'')
                    {
                        quote = ch;
                    }
                    else if (ch == '}')
                    {
                        closeBrace = idx;
                        break;
                    }
                }

                if (closeBrace < 0)
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Unclosed attribute braces on directive ':::{name}' at line {lineNum} of '{sourceLabel}'.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }

                var trailing = restTrimmed[(closeBrace + 1)..];
                if (!string.IsNullOrWhiteSpace(trailing))
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Unexpected trailing token '{trailing.Trim()}' after '}}' on directive ':::{name}' at line {lineNum} of '{sourceLabel}'.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }

                rawAttrs = restTrimmed[1..closeBrace];
            }
            else
            {
                if (!char.IsWhiteSpace(rawRest[0]))
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Malformed directive header at line {lineNum} of '{sourceLabel}': '{trimmedLine}'.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }

                posArg = restTrimmed;
                if (posArg.Contains('{') || posArg.Contains('}'))
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Unclosed or malformed attribute braces on directive ':::{name}' at line {lineNum} of '{sourceLabel}'.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }
            }
        }

        if (rawAttrs is not null)
        {
            int cursor = 0;
            foreach (Match m in DirectiveAttrPairRegex().Matches(rawAttrs))
            {
                var gap = rawAttrs[cursor..m.Index];
                if (!string.IsNullOrWhiteSpace(gap))
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Malformed attribute token '{gap.Trim()}' on directive ':::{name}' at line {lineNum} of '{sourceLabel}'. Expected key=value pairs.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }
                cursor = m.Index + m.Length;

                var k = m.Groups["k"].Value.Trim();
                var v = m.Groups["dq"].Success ? UnescapeQuotedValue(m.Groups["dq"].Value, '"')
                    : (m.Groups["sq"].Success ? UnescapeQuotedValue(m.Groups["sq"].Value, '\'') : m.Groups["bare"].Value);

                if (attrs.ContainsKey(k))
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Duplicate attribute '{k}' on directive ':::{name}' at line {lineNum} of '{sourceLabel}'.",
                        ErrorType.Validation,
                        Path: $"markdown:{lineNum}");
                }
                attrs[k] = v.Trim();
            }

            if (cursor < rawAttrs.Length && !string.IsNullOrWhiteSpace(rawAttrs[cursor..]))
            {
                return new Error(
                    "Markdown.InvalidDirectiveAttr",
                    $"Malformed attribute token '{rawAttrs[cursor..].Trim()}' on directive ':::{name}' at line {lineNum} of '{sourceLabel}'. Expected key=value pairs.",
                    ErrorType.Validation,
                    Path: $"markdown:{lineNum}");
            }
        }

        return (name, attrs, posArg);
    }

    public static Result ValidateDirectiveAttributes(
        Dictionary<string, string> attrs,
        HashSet<string> allowed,
        string directiveName,
        int lineNum,
        string sourceLabel)
    {
        foreach (var key in attrs.Keys)
        {
            if (!allowed.Contains(key))
            {
                var suggestion = TextSimilarity.FindClosest(key, allowed);
                var allowedList = string.Join(", ", allowed.OrderBy(a => a, StringComparer.Ordinal));
                return new Error(
                    "Markdown.InvalidDirectiveAttr",
                    $"Unknown attribute '{key}' on directive ':::{directiveName}' at line {lineNum} of '{sourceLabel}'. Allowed attributes: {allowedList}.",
                    ErrorType.Validation,
                    Path: $"markdown:{lineNum}",
                    Hint: suggestion is null ? null : $"Did you mean '{suggestion}'?");
            }
        }
        return Result.Success();
    }

    public static Result<ParsedDirectiveBody> ReadDirectiveBody(
        string[] lines,
        ref int lineIdx,
        int openLine,
        string sourceLabel,
        string directiveName,
        HashSet<string> allowedSubSections,
        string unclosedErrorCode = "Markdown.UnclosedDirective")
    {
        var mainBuffer = new StringBuilder();
        var subSections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var currentBuffer = mainBuffer;
        string? activeSection = null;
        string? innerCodeFence = null;
        bool closed = false;

        for (lineIdx = lineIdx + 1; lineIdx < lines.Length; lineIdx++)
        {
            var innerLine = lines[lineIdx];
            var innerTrim = innerLine.Trim();

            if (innerCodeFence is null && MarkdownFenceHelper.TryOpenCodeFence(innerTrim, out var innerToken))
            {
                innerCodeFence = innerToken;
                currentBuffer.AppendLine(innerLine);
                continue;
            }
            if (innerCodeFence is not null)
            {
                currentBuffer.AppendLine(innerLine);
                if (MarkdownFenceHelper.IsCloseCodeFence(innerTrim, innerCodeFence))
                    innerCodeFence = null;
                continue;
            }

            if (innerTrim == ":::")
            {
                closed = true;
                break;
            }

            if (innerTrim.StartsWith(":::", StringComparison.Ordinal))
            {
                var subMatch = DirectiveSubSectionRegex().Match(innerTrim);
                if (subMatch.Success)
                {
                    var sectionName = subMatch.Groups["section"].Value.Trim().ToLowerInvariant();
                    if (!allowedSubSections.Contains(sectionName))
                    {
                        var suggestion = allowedSubSections.Count > 0
                            ? TextSimilarity.FindClosest(sectionName, allowedSubSections)
                            : null;
                        var allowedDesc = allowedSubSections.Count > 0
                            ? $"Allowed sub-sections: {string.Join(", ", allowedSubSections.OrderBy(s => s, StringComparer.Ordinal).Select(s => $"':::{s}'"))}."
                            : $"Directive ':::{directiveName}' does not support sub-sections.";
                        return new Error(
                            "Markdown.UnknownSubSection",
                            $"Unknown sub-section ':::{sectionName}' inside ':::{directiveName}' at line {lineIdx + 1} of '{sourceLabel}'. {allowedDesc}",
                            ErrorType.Validation,
                            Path: $"markdown:{lineIdx + 1}",
                            Hint: suggestion is null ? null : $"Did you mean ':::{suggestion}'?");
                    }

                    if (string.Equals(activeSection, sectionName, StringComparison.OrdinalIgnoreCase) || subSections.ContainsKey(sectionName))
                    {
                        return new Error(
                            "Markdown.DuplicateSubSection",
                            $"Duplicate sub-section ':::{sectionName}' inside ':::{directiveName}' at line {lineIdx + 1} of '{sourceLabel}'.",
                            ErrorType.Validation,
                            Path: $"markdown:{lineIdx + 1}");
                    }

                    if (activeSection is not null)
                        subSections[activeSection] = currentBuffer.ToString().Trim();

                    activeSection = sectionName;
                    currentBuffer = new StringBuilder();
                    continue;
                }

                var unclosedMsg = string.Equals(unclosedErrorCode, "Markdown.UnclosedCallout", StringComparison.Ordinal)
                    ? $"Unclosed ':::' callout block starting at line {openLine} of '{sourceLabel}' before new fence '{innerTrim}' at line {lineIdx + 1}."
                    : $"Unclosed ':::{directiveName}' directive starting at line {openLine} of '{sourceLabel}' before new fence '{innerTrim}' at line {lineIdx + 1}.";
                return new Error(unclosedErrorCode, unclosedMsg, ErrorType.Validation, Path: $"markdown:{openLine}");
            }

            currentBuffer.AppendLine(innerLine);
        }

        if (!closed)
        {
            var label = string.Equals(unclosedErrorCode, "Markdown.UnclosedCallout", StringComparison.Ordinal)
                ? $"Unclosed ':::' callout block starting at line {openLine} of '{sourceLabel}'."
                : $"Unclosed ':::{directiveName}' directive starting at line {openLine} of '{sourceLabel}'.";
            return new Error(unclosedErrorCode, label, ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        if (activeSection is not null)
            subSections[activeSection] = currentBuffer.ToString().Trim();

        return new ParsedDirectiveBody(mainBuffer.ToString().Trim(), subSections);
    }

    public static Result<bool> TryParseBoolAttr(
        Dictionary<string, string> attrs,
        string key,
        bool defaultVal,
        string directiveTag,
        int openLine,
        string sourceLabel)
    {
        if (!attrs.TryGetValue(key, out var rawVal) || string.IsNullOrWhiteSpace(rawVal))
            return defaultVal;
        if (!bool.TryParse(rawVal, out bool parsed))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid boolean '{rawVal}' for '{key}' on '{directiveTag}' at line {openLine} of '{sourceLabel}'. Use 'true' or 'false'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        return parsed;
    }

    public static Result<string?> TryResolvePairAttr(
        Dictionary<string, string> attrs,
        string primaryKey,
        string secondaryKey,
        string directiveTag,
        bool required,
        string? requiredMsg,
        int openLine,
        string sourceLabel)
    {
        bool hasPrimary = attrs.TryGetValue(primaryKey, out var rawPrimary) && !string.IsNullOrWhiteSpace(rawPrimary);
        bool hasSecondary = attrs.TryGetValue(secondaryKey, out var rawSecondary) && !string.IsNullOrWhiteSpace(rawSecondary);
        if (hasPrimary && hasSecondary)
            return new Error("Markdown.InvalidDirectiveAttr", $"Specify either '{primaryKey}' or '{secondaryKey}' on '{directiveTag}' at line {openLine} of '{sourceLabel}', not both.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (!hasPrimary && !hasSecondary)
            return required
                ? new Error("Markdown.InvalidDirectiveAttr", requiredMsg ?? $"'{directiveTag}' at line {openLine} of '{sourceLabel}' requires '{primaryKey}' or '{secondaryKey}'.", ErrorType.Validation, Path: $"markdown:{openLine}")
                : (string?)null;
        return (hasPrimary ? rawPrimary! : rawSecondary!).Trim();
    }

    public static Result<(string CleanedText, string? ImagePath, string? Caption)> ExtractSingleStandaloneImage(
        string rawBody,
        int openLine,
        string sourceLabel,
        string errorCode,
        string multipleImagesMsg,
        string? initialImagePath,
        bool normalizeNewlines = false)
    {
        var input = normalizeNewlines ? rawBody.Replace("\r\n", "\n") : rawBody;
        var linesOut = new List<string>();
        string? imagePath = initialImagePath;
        string? caption = null;
        string? codeFence = null;

        foreach (var rawLine in input.Split('\n'))
        {
            var trimmedLine = rawLine.Trim();
            if (MarkdownFenceHelper.TryUpdateFenceState(trimmedLine, ref codeFence))
            {
                linesOut.Add(rawLine);
                continue;
            }
            if (codeFence is not null)
            {
                linesOut.Add(rawLine);
                continue;
            }
            if (TryParseStandaloneImage(trimmedLine, out _, out var imgLinePath, out var imgCap))
            {
                if (imagePath is not null)
                    return new Error(errorCode, multipleImagesMsg, ErrorType.Validation, Path: $"markdown:{openLine}");
                imagePath = imgLinePath;
                if (!string.IsNullOrWhiteSpace(imgCap))
                    caption ??= imgCap.Trim();
            }
            else
            {
                linesOut.Add(rawLine);
            }
        }

        return (string.Join('\n', linesOut).Trim(), imagePath, caption);
    }

    public static Result<string?> ResolveExplanation(
        Dictionary<string, string> attrs,
        ParsedDirectiveBody body,
        int openLine,
        string sourceLabel)
    {
        bool hasAttr = attrs.TryGetValue("explanation", out var rawAttr) && !string.IsNullOrWhiteSpace(rawAttr);
        bool hasSection = body.SubSections.TryGetValue("explanation", out var rawSec) && !string.IsNullOrWhiteSpace(rawSec);
        if (hasAttr && hasSection)
        {
            return new Error(
                "Markdown.DuplicateSubSection",
                $"Directive at line {openLine} of '{sourceLabel}' specifies both explanation=\"...\" attribute and ':::explanation' sub-section. Use only one.",
                ErrorType.Validation,
                Path: $"markdown:{openLine}");
        }
        return hasSection ? rawSec!.Trim() : (hasAttr ? rawAttr!.Trim() : (string?)null);
    }

    public static Result<Dictionary<string, string>?> TryResolveLayoutOverrides(
        ParsedDirectiveBody body,
        int openLine,
        string sourceLabel)
    {
        if (!body.SubSections.TryGetValue("layout", out var rawLayout))
            return Result<Dictionary<string, string>?>.Success(null);
        return ParseLayoutSubSection(rawLayout, openLine, sourceLabel);
    }

    public static Result<Dictionary<string, string>?> ParseLayoutSubSection(string? raw, int openLine, string sourceLabel)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<Dictionary<string, string>?>.Success(null);

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in raw.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;
            int colon = trimmed.IndexOf(':');
            if (colon <= 0)
            {
                return new Error(
                    "Markdown.InvalidDirectiveAttr",
                    $"Invalid ':::layout' entry '{trimmed}' in directive at line {openLine} of '{sourceLabel}'. Expected 'property: value'.",
                    ErrorType.Validation,
                    Path: $"markdown:{openLine}");
            }
            var prop = trimmed[..colon].Trim();
            var val = UnquoteYamlScalar(trimmed[(colon + 1)..]);
            overrides[prop] = val;
        }
        return Result<Dictionary<string, string>?>.Success(overrides.Count > 0 ? overrides : null);
    }

    public static Result<(double X, double Y, double W, double H)> ParseYamlRect(
        string raw,
        string errorCode,
        string directiveTag,
        int openLine,
        string sourceLabel)
    {
        var t = raw.Trim();
        if (!t.StartsWith('[') || !t.EndsWith(']'))
            return new Error(errorCode, $"Invalid 'rect' syntax in '{directiveTag}' at line {openLine} of '{sourceLabel}'. Expected '[x, y, w, h]'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        var parts = SplitRespectingQuotes(t[1..^1], ',');
        if (parts.Count != 4 ||
            !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
            !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
            !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
            !double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double h))
        {
            return new Error(errorCode, $"Invalid 'rect' numbers '{raw}' in '{directiveTag}' at line {openLine} of '{sourceLabel}'. Expected 4 invariant floats [x, y, w, h].", ErrorType.Validation, Path: $"markdown:{openLine}");
        }
        return (x, y, w, h);
    }

    public static Result<bool> TryApplyYamlBoxCoord(
        string key,
        string val,
        string errorCode,
        string directiveTag,
        int openLine,
        string sourceLabel,
        ref double? x,
        ref double? y,
        ref double? w,
        ref double? h)
    {
        if (key == "rect")
        {
            var rectRes = ParseYamlRect(val, errorCode, directiveTag, openLine, sourceLabel);
            if (!rectRes.IsSuccess) return rectRes.Error!;
            (x, y, w, h) = rectRes.Value;
            return true;
        }

        if (key is "x" or "y" or "w" or "h")
        {
            if (!double.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                return new Error(errorCode, $"Invalid coordinate '{key}: {val}' in '{directiveTag}' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (key == "x") x = num;
            else if (key == "y") y = num;
            else if (key == "w") w = num;
            else h = num;
            return true;
        }

        return false;
    }

    public static string UnescapeQuotedValue(string raw, char quoteChar)
    {
        if (string.IsNullOrEmpty(raw) || !raw.Contains('\\'))
            return raw;

        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                char next = raw[i + 1];
                if (next == '\\' || next == quoteChar)
                {
                    sb.Append(next);
                    i++;
                    continue;
                }
            }
            sb.Append(raw[i]);
        }
        return sb.ToString();
    }

    public static string ReadYamlLiteralBlock(string[] lines, ref int index, int endExclusive, int parentIndent)
    {
        var blockLines = new List<string>();
        int blockIndent = -1;
        while (index + 1 < endExclusive)
        {
            var nextRaw = lines[index + 1];
            if (string.IsNullOrWhiteSpace(nextRaw))
            {
                blockLines.Add(string.Empty);
                index++;
                continue;
            }

            int leading = 0;
            while (leading < nextRaw.Length && nextRaw[leading] == ' ')
                leading++;

            if (leading <= parentIndent)
                break;

            if (blockIndent < 0)
                blockIndent = leading;

            int strip = Math.Min(leading, blockIndent);
            blockLines.Add(nextRaw[strip..]);
            index++;
        }

        while (blockLines.Count > 0 && blockLines[^1].Length == 0)
            blockLines.RemoveAt(blockLines.Count - 1);

        return string.Join('\n', blockLines);
    }

    public static string UnquoteYamlScalar(string raw)
    {
        var t = raw.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
            return UnescapeQuotedValue(t[1..^1], '"').Trim();
        if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'')
            return UnescapeQuotedValue(t[1..^1], '\'').Trim();
        return t;
    }

    public static bool TryParseStandaloneImage(string trimmedLine, out string alt, out string path, out string? caption)
    {
        alt = string.Empty;
        path = string.Empty;
        caption = null;

        if (!trimmedLine.StartsWith("![", StringComparison.Ordinal) || !trimmedLine.EndsWith(')'))
            return false;

        int closeBracket = -1;
        for (int i = 2; i < trimmedLine.Length; i++)
        {
            if (trimmedLine[i] == ']' && !Phase1PayloadRules.IsEscaped(trimmedLine, i))
            {
                closeBracket = i;
                break;
            }
        }
        if (closeBracket < 0 || closeBracket + 1 >= trimmedLine.Length || trimmedLine[closeBracket + 1] != '(')
            return false;

        int parenDepth = 1;
        char activeQuote = '\0';
        bool inAngle = false;
        int closeParen = -1;
        for (int i = closeBracket + 2; i < trimmedLine.Length; i++)
        {
            char ch = trimmedLine[i];
            if (inAngle)
            {
                if (ch == '>' && !Phase1PayloadRules.IsEscaped(trimmedLine, i))
                    inAngle = false;
                continue;
            }
            if (activeQuote != '\0')
            {
                if (ch == activeQuote && !Phase1PayloadRules.IsEscaped(trimmedLine, i))
                    activeQuote = '\0';
                continue;
            }
            if (ch == '<' && i == closeBracket + 2)
            {
                inAngle = true;
                continue;
            }
            if (ch is '"' or '\'' && i > closeBracket + 2 && char.IsWhiteSpace(trimmedLine[i - 1]))
            {
                activeQuote = ch;
                continue;
            }
            if (ch == '(' && !Phase1PayloadRules.IsEscaped(trimmedLine, i))
            {
                parenDepth++;
                continue;
            }
            if (ch == ')' && !Phase1PayloadRules.IsEscaped(trimmedLine, i))
            {
                parenDepth--;
                if (parenDepth == 0)
                {
                    closeParen = i;
                    break;
                }
            }
        }

        if (closeParen != trimmedLine.Length - 1)
            return false;

        alt = UnescapeMarkdownAlt(trimmedLine[2..closeBracket].Trim());
        var inner = trimmedLine[(closeBracket + 2)..closeParen].Trim();
        if (inner.Length == 0)
            return false;

        string? parsedCaption = null;
        string rawDestination = inner;

        if (inner.StartsWith('<'))
        {
            int closeAngle = inner.IndexOf('>');
            if (closeAngle <= 1) return false;
            rawDestination = inner[1..closeAngle].Trim();
            var rest = inner[(closeAngle + 1)..].Trim();
            if (rest.Length > 0)
            {
                if (!TryParseQuotedCaption(rest, out parsedCaption))
                    return false;
            }
        }
        else if ((inner.EndsWith('"') || inner.EndsWith('\'')) && !Phase1PayloadRules.IsEscaped(inner, inner.Length - 1))
        {
            char quote = inner[^1];
            int openQuote = -1;
            for (int idx = 1; idx < inner.Length - 1; idx++)
            {
                if (inner[idx] == quote && char.IsWhiteSpace(inner[idx - 1]) && !Phase1PayloadRules.IsEscaped(inner, idx))
                {
                    openQuote = idx;
                    break;
                }
            }
            if (openQuote > 0)
            {
                rawDestination = inner[..openQuote].Trim();
                parsedCaption = UnescapeQuotedValue(inner[(openQuote + 1)..^1], quote).Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(rawDestination))
            return false;

        path = rawDestination;
        caption = parsedCaption ?? (string.IsNullOrWhiteSpace(alt) ? null : alt);
        return true;
    }

    private static string UnescapeMarkdownAlt(string rawAlt)
    {
        if (rawAlt.IndexOf('\\') < 0)
            return rawAlt;

        var sb = new StringBuilder(rawAlt.Length);
        for (int i = 0; i < rawAlt.Length; i++)
        {
            if (rawAlt[i] == '\\' && i + 1 < rawAlt.Length && rawAlt[i + 1] is ']' or '\\')
            {
                sb.Append(rawAlt[++i]);
                continue;
            }
            sb.Append(rawAlt[i]);
        }
        return sb.ToString();
    }

    private static bool TryParseQuotedCaption(string raw, out string? caption)
    {
        caption = null;
        if (raw.Length < 2) return false;
        char q = raw[0];
        if ((q == '"' || q == '\'') && raw[^1] == q && !Phase1PayloadRules.IsEscaped(raw, raw.Length - 1))
        {
            caption = UnescapeQuotedValue(raw[1..^1], q).Trim();
            return true;
        }
        return false;
    }

    public static List<string> SplitRespectingQuotes(string input, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        char activeQuote = '\0';

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (activeQuote != '\0')
            {
                current.Append(c);
                if (c == activeQuote && !Phase1PayloadRules.IsEscaped(input, i))
                    activeQuote = '\0';
            }
            else if (c == '"' || c == '\'')
            {
                activeQuote = c;
                current.Append(c);
            }
            else if (c == separator)
            {
                var item = current.ToString().Trim();
                if (item.Length > 0) parts.Add(item);
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        var tail = current.ToString().Trim();
        if (tail.Length > 0) parts.Add(tail);
        return parts;
    }
}
