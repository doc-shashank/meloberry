using System.Text;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Payloads;

public static partial class PayloadRules
{
    public static bool IsEscaped(string text, int index)
    {
        int backslashes = 0;
        for (int k = index - 1; k >= 0 && text[k] == '\\'; k--)
            backslashes++;
        return (backslashes & 1) == 1;
    }

    public static bool TrySkipInlineCodeSpan(string text, int index, out int nextIndex)
    {
        nextIndex = index;
        if (string.IsNullOrEmpty(text) || index < 0 || index >= text.Length || text[index] != '`' || IsEscaped(text, index))
            return false;

        int runLen = 0;
        while (index + runLen < text.Length && text[index + runLen] == '`')
            runLen++;

        int j = index + runLen;
        while (j < text.Length)
        {
            if (text[j] == '`')
            {
                int closeLen = 0;
                while (j + closeLen < text.Length && text[j + closeLen] == '`')
                    closeLen++;
                if (closeLen == runLen)
                {
                    nextIndex = j + closeLen;
                    return true;
                }
                j += closeLen;
                continue;
            }
            j++;
        }
        return false;
    }

    public static bool TrySkipMathSpan(string text, int index, out int nextIndex)
    {
        nextIndex = index;
        if (string.IsNullOrEmpty(text) || index < 0 || index >= text.Length || text[index] != '$' || IsEscaped(text, index))
            return false;

        // Display math: $$...$$
        if (index + 1 < text.Length && text[index + 1] == '$')
        {
            for (int j = index + 2; j + 1 < text.Length; j++)
            {
                if (text[j] == '$' && text[j + 1] == '$' && !IsEscaped(text, j))
                {
                    nextIndex = j + 2;
                    return true;
                }
            }
            return false;
        }

        // Inline math: $...$
        if (index + 1 >= text.Length || char.IsWhiteSpace(text[index + 1]))
            return false;

        for (int j = index + 1; j < text.Length; j++)
        {
            if (text[j] == '\n' && j + 1 < text.Length && text[j + 1] == '\n')
                return false;
            if (text[j] == '\r' && j + 3 < text.Length && text[j + 1] == '\n' && text[j + 2] == '\r' && text[j + 3] == '\n')
                return false;
            if (text[j] == '$' && !IsEscaped(text, j))
            {
                if (j > index + 1 && !char.IsWhiteSpace(text[j - 1]) &&
                    !(j + 1 < text.Length && char.IsAsciiDigit(text[j + 1])))
                {
                    nextIndex = j + 1;
                    return true;
                }
                return false;
            }
        }
        return false;
    }

    public static List<string> SplitPipeAliases(string raw)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        int i = 0;
        while (i < raw.Length)
        {
            if (TrySkipInlineCodeSpan(raw, i, out int afterCode))
            {
                current.Append(raw, i, afterCode - i);
                i = afterCode;
                continue;
            }
            if (TrySkipMathSpan(raw, i, out int afterMath))
            {
                current.Append(raw, i, afterMath - i);
                i = afterMath;
                continue;
            }

            if (raw[i] == '|')
            {
                if (IsEscaped(raw, i))
                {
                    if (current.Length > 0 && current[^1] == '\\')
                        current.Length--;
                    current.Append('|');
                }
                else
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                i++;
                continue;
            }

            current.Append(raw[i]);
            i++;
        }
        parts.Add(current.ToString());
        return parts;
    }

    internal static bool HasMatchingCodeFenceClose(string span, int startIndex, int tickLen)
    {
        int j = startIndex;
        while (j < span.Length)
        {
            if (span[j] == '`')
            {
                int runLen = 0;
                while (j + runLen < span.Length && span[j + runLen] == '`') runLen++;
                if (runLen == tickLen)
                    return true;
                j += runLen;
                continue;
            }
            j++;
        }
        return false;
    }
}

public static partial class PayloadRules
{
    public static IEnumerable<string> EnumerateArticleBlockMarkdownStrings(SessionComponent comp)
    {
        if (comp.Kind != ComponentKind.Article) yield break;

        foreach (var b in comp.ArticleBlocks)
        {
            if (DomainContentSpecRegistry.TryGetByBlockKind(b.Kind, out var descriptor))
            {
                foreach (var text in descriptor.EnumerateBlockMarkdownStrings(b))
                    yield return text;
            }
        }

        foreach (var card in comp.LinkCards)
        {
            if (!string.IsNullOrWhiteSpace(card.Title)) yield return card.Title;
            if (!string.IsNullOrWhiteSpace(card.Text)) yield return card.Text;
        }
    }

    public static IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
    {
        if (DomainContentSpecRegistry.TryGetByQuestionType(question.Type, out var descriptor))
        {
            foreach (var text in descriptor.EnumerateQuestionMarkdownStrings(question))
                yield return text;
        }
    }
}
