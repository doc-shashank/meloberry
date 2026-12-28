using System.Net;
using System.Text;

namespace Meloberry.Domain.Kernel;

public static class MarkdownUrlPolicy
{
    private static readonly HashSet<string> AllowedLinkSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http",
        "https",
        "mailto",
        "mby"
    };

    private static readonly HashSet<string> AllowedImageSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http",
        "https"
    };

    public static bool IsSafeLinkHref(string? rawUrl) => IsSafeUrl(rawUrl, AllowedLinkSchemes);

    public static bool IsSafeImageSrc(string? rawUrl) => IsSafeUrl(rawUrl, AllowedImageSchemes);

    private static bool IsSafeUrl(string? rawUrl, HashSet<string> allowedSchemes)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        var normalized = NormalizeForSchemeCheck(rawUrl);
        if (string.IsNullOrEmpty(normalized))
            return false;

        // Reject protocol-relative URLs (e.g. //evil.example/x or /\evil.example/x)
        if (normalized.StartsWith("//", StringComparison.Ordinal) ||
            normalized.StartsWith(@"/\", StringComparison.Ordinal) ||
            normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // Fragment-only URLs are always safe
        if (normalized[0] == '#')
            return true;

        // If a ':' appears before the first '/', '?', or '#', treat it as a scheme
        int colonIdx = -1;
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c is '/' or '?' or '#')
                break;
            if (c == ':')
            {
                colonIdx = i;
                break;
            }
        }

        if (colonIdx < 0)
            return true; // Relative path with no scheme

        var scheme = normalized[..colonIdx];
        return scheme.Length > 0 && allowedSchemes.Contains(scheme);
    }

    private static string NormalizeForSchemeCheck(string rawUrl)
    {
        var decoded = rawUrl;
        for (int pass = 0; pass < 3; pass++)
        {
            var next = WebUtility.HtmlDecode(decoded);
            next = DecodeLenientNumericHtmlEntities(next);
            if (string.Equals(next, decoded, StringComparison.Ordinal))
                break;
            decoded = next;
        }

        decoded = DecodeControlAndWhitespacePercentEscapes(decoded);

        var sb = new StringBuilder(decoded.Length);
        foreach (char c in decoded)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
                continue;
            sb.Append(c);
        }

        return sb.ToString();
    }

    private static string DecodeLenientNumericHtmlEntities(string input)
    {
        if (!input.Contains("&#", StringComparison.Ordinal))
            return input;

        var sb = new StringBuilder(input.Length);
        int i = 0;
        while (i < input.Length)
        {
            if (input[i] == '&' && i + 2 < input.Length && input[i + 1] == '#')
            {
                int pos = i + 2;
                bool isHex = false;
                if (pos < input.Length && (input[pos] is 'x' or 'X'))
                {
                    isHex = true;
                    pos++;
                }

                int digitsStart = pos;
                long codePoint = 0;
                while (pos < input.Length)
                {
                    int digit = isHex ? HexVal(input[pos]) : (input[pos] is >= '0' and <= '9' ? input[pos] - '0' : -1);
                    if (digit < 0)
                        break;
                    if (codePoint <= 0x10FFFF)
                        codePoint = (codePoint * (isHex ? 16 : 10)) + digit;
                    pos++;
                }

                if (pos > digitsStart)
                {
                    if (pos < input.Length && input[pos] == ';')
                        pos++;

                    if (codePoint is > 0 and <= 0x10FFFF && !(codePoint is >= 0xD800 and <= 0xDFFF))
                    {
                        sb.Append(char.ConvertFromUtf32((int)codePoint));
                        i = pos;
                        continue;
                    }
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string DecodeControlAndWhitespacePercentEscapes(string input)
    {
        if (!input.Contains('%'))
            return input;

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] == '%' && i + 2 < input.Length &&
                TryParseHexByte(input[i + 1], input[i + 2], out byte value) &&
                value <= 0x20)
            {
                // Drop percent-encoded ASCII control characters and spaces (%00-%20)
                i += 2;
                continue;
            }

            sb.Append(input[i]);
        }

        return sb.ToString();
    }

    private static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        value = 0;
        int h = HexVal(hi);
        int l = HexVal(lo);
        if (h < 0 || l < 0)
            return false;
        value = (byte)((h << 4) | l);
        return true;
    }

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };
}
