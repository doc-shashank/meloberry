using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using SkiaSharp;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Unified magic-byte, SVG security, UTF-8 text, raster header dimension, and canonical filename
/// inspection utility shared across <see cref="FileContentInspector"/>,
/// <see cref="SqliteUploadVaultStore"/>, and <see cref="NativeImageProcessor"/>.
/// </summary>
internal static partial class MediaFileProbe
{
    public const int HeaderProbeBytes = 16;
    public const long MaxMarkdownNoteBytes = 10L * 1024 * 1024;
    public const int MaxSvgBytes = 5 * 1024 * 1024;
    private const int MaxSvgNodes = 50_000;
    public const int MaxRasterDimension = 16384;
    public const long MaxRasterPixels = 100_000_000L;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly HashSet<string> BlockedSvgElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "iframe", "frame", "frameset", "object", "embed", "applet",
        "meta", "base", "link", "form", "input", "button", "textarea", "select",
        "handler", "listener", "audio", "video", "source"
    };

    private static readonly HashSet<string> SmilAnimationElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "set", "animate", "animateMotion", "animateTransform", "animateColor", "discard"
    };

    private static readonly HashSet<string> SvgUriAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "href", "src", "action", "formaction", "data"
    };

    private static readonly string[] SafeRasterDataUriPrefixes =
    [
        "data:image/png;base64,",
        "data:image/jpeg;base64,",
        "data:image/jpg;base64,",
        "data:image/gif;base64,",
        "data:image/webp;base64,",
        "data:image/bmp;base64,"
    ];

    [GeneratedRegex(@"url\s*\((?<target>[^)]*)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CssUrlRegex();

    [GeneratedRegex(@"/\*[\s\S]*?\*/", RegexOptions.Compiled)]
    private static partial Regex CssCommentRegex();

    public static async Task<int> ReadHeaderBytesAsync(FileStream fs, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await fs.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    public static bool TryDetectPdfHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 5 &&
        header[0] == (byte)'%' &&
        header[1] == (byte)'P' &&
        header[2] == (byte)'D' &&
        header[3] == (byte)'F' &&
        header[4] == (byte)'-';

    public static bool CouldBeSvgHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 4 || header.Contains((byte)0))
            return false;

        int i = 0;
        if (header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
            i = 3;

        while (i < header.Length && header[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;

        return i >= header.Length || header[i] == (byte)'<';
    }

    public static bool TryDetectRasterImageExtension(ReadOnlySpan<byte> bytes, out string extension)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            extension = ".png";
            return true;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            extension = ".jpg";
            return true;
        }

        if (bytes.Length >= 6 &&
            bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8' &&
            (bytes[4] == '7' || bytes[4] == '9') && bytes[5] == 'a')
        {
            extension = ".gif";
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            extension = ".webp";
            return true;
        }

        if (bytes.Length >= 2 && bytes[0] == 'B' && bytes[1] == 'M')
        {
            extension = ".bmp";
            return true;
        }

        extension = string.Empty;
        return false;
    }

    public static bool TryDetectImageExtension(ReadOnlySpan<byte> bytes, out string extension)
    {
        if (TryDetectRasterImageExtension(bytes, out extension))
            return true;

        if (bytes.Length >= 4 && bytes.Length <= MaxSvgBytes && !bytes.Contains((byte)0))
        {
            try
            {
                var fullText = StrictUtf8.GetString(bytes).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                var probe = fullText.Length > 1024 ? fullText[..1024] : fullText;
                if ((probe.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                     (probe.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                      probe.Contains("<svg", StringComparison.OrdinalIgnoreCase))) &&
                    IsSafeSvgDocument(fullText))
                {
                    extension = ".svg";
                    return true;
                }
            }
            catch { }
        }

        extension = string.Empty;
        return false;
    }

    internal static bool IsSafeSvgDocument(string svgText)
    {
        if (string.IsNullOrWhiteSpace(svgText) || svgText.Length > MaxSvgBytes)
            return false;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSvgBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true
        };

        try
        {
            using var sr = new StringReader(svgText);
            using var reader = XmlReader.Create(sr, settings);

            bool sawRoot = false;
            int nodeCount = 0;
            int styleDepth = 0;

            while (reader.Read())
            {
                if (++nodeCount > MaxSvgNodes)
                    return false;

                switch (reader.NodeType)
                {
                    case XmlNodeType.DocumentType:
                    case XmlNodeType.EntityReference:
                        return false;

                    case XmlNodeType.ProcessingInstruction:
                        if (!string.Equals(reader.Name, "xml", StringComparison.OrdinalIgnoreCase))
                            return false;
                        break;

                    case XmlNodeType.Element:
                    {
                        var localName = reader.LocalName;
                        if (!sawRoot)
                        {
                            if (!string.Equals(localName, "svg", StringComparison.OrdinalIgnoreCase))
                                return false;
                            sawRoot = true;
                        }

                        if (BlockedSvgElements.Contains(localName))
                            return false;

                        bool isSmil = SmilAnimationElements.Contains(localName);
                        bool isEmpty = reader.IsEmptyElement;

                        if (reader.HasAttributes)
                        {
                            while (reader.MoveToNextAttribute())
                            {
                                var attrLocal = reader.LocalName;
                                var attrVal = reader.Value ?? string.Empty;

                                if (attrLocal.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                                    return false;

                                if (SvgUriAttributes.Contains(attrLocal) && !IsSafeSvgUri(attrVal))
                                    return false;

                                if (string.Equals(attrLocal, "style", StringComparison.OrdinalIgnoreCase) && !IsSafeSvgCss(attrVal))
                                    return false;

                                if (isSmil && !IsSafeSmilAttribute(attrLocal, attrVal))
                                    return false;

                                if (attrVal.Contains("url(", StringComparison.OrdinalIgnoreCase) && !AreAllCssUrlsLocalFragments(attrVal))
                                    return false;
                            }
                            reader.MoveToElement();
                        }

                        if (!isEmpty && string.Equals(localName, "style", StringComparison.OrdinalIgnoreCase))
                            styleDepth++;
                        break;
                    }

                    case XmlNodeType.EndElement:
                        if (styleDepth > 0 && string.Equals(reader.LocalName, "style", StringComparison.OrdinalIgnoreCase))
                            styleDepth--;
                        break;

                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        if (styleDepth > 0 && !IsSafeSvgCss(reader.Value ?? string.Empty))
                            return false;
                        break;
                }
            }

            return sawRoot;
        }
        catch (XmlException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsSafeSmilAttribute(string attrLocal, string attrVal)
    {
        if (string.Equals(attrLocal, "attributeName", StringComparison.OrdinalIgnoreCase))
        {
            var target = CompactAscii(attrVal);
            if (target.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("href", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(":href", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("src", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("style", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("action", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("formaction", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("data", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (attrLocal.Equals("to", StringComparison.OrdinalIgnoreCase) ||
            attrLocal.Equals("from", StringComparison.OrdinalIgnoreCase) ||
            attrLocal.Equals("by", StringComparison.OrdinalIgnoreCase) ||
            attrLocal.Equals("values", StringComparison.OrdinalIgnoreCase))
        {
            var compact = CompactAscii(attrVal);
            if (compact.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
                compact.Contains("vbscript:", StringComparison.OrdinalIgnoreCase) ||
                compact.Contains("data:", StringComparison.OrdinalIgnoreCase) ||
                compact.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
                compact.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
                compact.Contains("file://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeSvgUri(string rawUri)
    {
        var compact = CompactAscii(rawUri);
        if (string.IsNullOrEmpty(compact))
            return false;

        if (compact[0] == '#')
            return true;

        foreach (var prefix in SafeRasterDataUriPrefixes)
        {
            if (compact.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsSafeSvgCss(string cssText)
    {
        if (string.IsNullOrWhiteSpace(cssText))
            return true;

        var stripped = CssCommentRegex().Replace(DecodeCssEscapes(cssText), string.Empty);
        var compact = CompactAscii(stripped);

        if (compact.Contains("@import", StringComparison.OrdinalIgnoreCase) ||
            compact.Contains("expression(", StringComparison.OrdinalIgnoreCase) ||
            compact.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
            compact.Contains("vbscript:", StringComparison.OrdinalIgnoreCase) ||
            compact.Contains("-moz-binding", StringComparison.OrdinalIgnoreCase) ||
            compact.Contains("behavior:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return AreAllCssUrlsLocalFragments(stripped);
    }

    private static bool AreAllCssUrlsLocalFragments(string text)
    {
        foreach (Match match in CssUrlRegex().Matches(text))
        {
            var target = match.Groups["target"].Value.Trim().Trim('"', '\'');
            var compact = CompactAscii(target);
            if (string.IsNullOrEmpty(compact) || compact[0] != '#')
                return false;
        }
        return true;
    }

    private static string DecodeCssEscapes(string css)
    {
        if (!css.Contains('\\'))
            return css;

        var sb = new StringBuilder(css.Length);
        for (int i = 0; i < css.Length; i++)
        {
            if (css[i] == '\\' && i + 1 < css.Length)
            {
                int hexStart = i + 1;
                int hexLen = 0;
                while (hexStart + hexLen < css.Length && hexLen < 6 && Uri.IsHexDigit(css[hexStart + hexLen]))
                    hexLen++;

                if (hexLen > 0)
                {
                    if (int.TryParse(css.AsSpan(hexStart, hexLen), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp) &&
                        cp > 0 && cp <= 0x10FFFF && !(cp >= 0xD800 && cp <= 0xDFFF))
                    {
                        sb.Append(char.ConvertFromUtf32(cp));
                    }
                    i = hexStart + hexLen - 1;
                    if (i + 1 < css.Length && char.IsWhiteSpace(css[i + 1]))
                        i++;
                    continue;
                }

                i++;
                sb.Append(css[i]);
                continue;
            }

            sb.Append(css[i]);
        }

        return sb.ToString();
    }

    private static string CompactAscii(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static bool TryDecodeStrictUtf8Text(byte[] bytes, out string text)
    {
        if (bytes.AsSpan().Contains((byte)0))
        {
            text = string.Empty;
            return false;
        }

        try
        {
            ReadOnlySpan<byte> payload = bytes;
            if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
                payload = payload[3..];
            text = StrictUtf8.GetString(payload);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    public static string SanitizeStem(string rawFileName, string defaultStem = "image")
    {
        var stem = Path.GetFileNameWithoutExtension(rawFileName);
        if (string.IsNullOrWhiteSpace(stem)) stem = defaultStem;
        foreach (char invalid in Path.GetInvalidFileNameChars())
            stem = stem.Replace(invalid, '_');
        while (stem.Contains("..", StringComparison.Ordinal))
            stem = stem.Replace("..", "_", StringComparison.Ordinal);
        stem = stem.Trim('.', ' ');
        return string.IsNullOrWhiteSpace(stem) ? defaultStem : stem;
    }

    public static string SanitizeDisplayName(string rawFileName, string canonicalExt, string defaultStem = "asset") =>
        $"{SanitizeStem(rawFileName, defaultStem)}{canonicalExt}";

    public static string BuildCanonicalAssetFileName(
        string originalPath,
        string hash8,
        string canonicalExtension,
        string defaultStem = "image")
    {
        var safeName = SanitizeStem(originalPath, defaultStem);
        if (safeName.EndsWith($"_{hash8}", StringComparison.OrdinalIgnoreCase))
            return $"{safeName}{canonicalExtension}";
        return $"{safeName}_{hash8}{canonicalExtension}";
    }

    /// <summary>
    /// Validates that a raster image file has both a valid container header/structure and positive
    /// pixel dimensions, rejecting truncated headers (e.g., 16-byte JPEG or 22-byte PNG stubs).
    /// </summary>
    public static bool TryValidateRasterImageFile(string filePath, string expectedExtension, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        if (!TryProbeRasterDimensions(filePath, out width, out height))
            return false;

        if (width <= 0 || height <= 0 ||
            width > MaxRasterDimension || height > MaxRasterDimension ||
            (long)width * height > MaxRasterPixels)
        {
            return false;
        }

        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bool headerOk = expectedExtension.Trim().ToLowerInvariant() switch
                {
                    ".png" => ValidatePngHeader(fs),
                    ".jpg" or ".jpeg" => fs.Length >= 24,
                    ".gif" => fs.Length >= 14,
                    ".bmp" => ValidateBmpHeader(fs),
                    ".webp" => fs.Length >= 30,
                    _ => true
                };
                if (!headerOk)
                    return false;
            }

            using var codecStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var codec = SKCodec.Create(codecStream);
            return codec is not null && codec.Info.Width == width && codec.Info.Height == height;
        }
        catch
        {
            return false;
        }
    }

    private static bool ValidatePngHeader(FileStream fs)
    {
        // Minimum valid PNG: 8-byte signature + 25-byte IHDR chunk + at least one trailing chunk
        if (fs.Length < 45)
            return false;
        Span<byte> buf = stackalloc byte[24];
        if (fs.Read(buf) < 24)
            return false;
        int ihdrLen = BinaryPrimitives.ReadInt32BigEndian(buf.Slice(8, 4));
        return ihdrLen == 13 && buf[12] == (byte)'I' && buf[13] == (byte)'H' && buf[14] == (byte)'D' && buf[15] == (byte)'R';
    }

    private static bool ValidateBmpHeader(FileStream fs)
    {
        if (fs.Length < 26)
            return false;
        Span<byte> buf = stackalloc byte[18];
        if (fs.Read(buf) < 18)
            return false;
        int dibSize = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(14, 4));
        return dibSize >= 12;
    }

    /// <summary>
    /// Fast, zero-dependency binary header dimension probe supporting PNG, JPEG, GIF, BMP, and WebP.
    /// </summary>
    public static bool TryProbeRasterDimensions(string filePath, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 10) return false;

            Span<byte> header = stackalloc byte[32];
            int read = fs.Read(header);
            var span = header[..read];

            // PNG: IHDR chunk width/height at offset 16..24 (big-endian)
            if (read >= 24 &&
                span[0] == 0x89 && span[1] == 0x50 && span[2] == 0x4E && span[3] == 0x47 &&
                span[12] == (byte)'I' && span[13] == (byte)'H' && span[14] == (byte)'D' && span[15] == (byte)'R')
            {
                width = BinaryPrimitives.ReadInt32BigEndian(span.Slice(16, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(span.Slice(20, 4));
                return width > 0 && height > 0;
            }

            // GIF: logical screen width/height at offset 6..10 (little-endian)
            if (read >= 10 &&
                span[0] == 'G' && span[1] == 'I' && span[2] == 'F' && span[3] == '8')
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6, 2));
                height = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(8, 2));
                return width > 0 && height > 0;
            }

            // BMP: DIB header at offset 18..26 (little-endian signed int32)
            if (read >= 26 && span[0] == 'B' && span[1] == 'M')
            {
                width = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(span.Slice(18, 4)));
                height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(span.Slice(22, 4)));
                return width > 0 && height > 0;
            }

            // WebP: VP8X, VP8L, or VP8
            if (read >= 30 &&
                span[0] == 'R' && span[1] == 'I' && span[2] == 'F' && span[3] == 'F' &&
                span[8] == 'W' && span[9] == 'E' && span[10] == 'B' && span[11] == 'P')
            {
                if (span[12] == 'V' && span[13] == 'P' && span[14] == '8' && span[15] == 'X')
                {
                    width = 1 + (span[24] | (span[25] << 8) | (span[26] << 16));
                    height = 1 + (span[27] | (span[28] << 8) | (span[29] << 16));
                    return width > 0 && height > 0;
                }
                if (span[12] == 'V' && span[13] == 'P' && span[14] == '8' && span[15] == 'L' && span[20] == 0x2F)
                {
                    uint bits = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(21, 4));
                    width = (int)(bits & 0x3FFF) + 1;
                    height = (int)((bits >> 14) & 0x3FFF) + 1;
                    return width > 0 && height > 0;
                }
                if (span[12] == 'V' && span[13] == 'P' && span[14] == '8' && span[15] == ' ' &&
                    span[23] == 0x9D && span[24] == 0x01 && span[25] == 0x2A)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(26, 2)) & 0x3FFF;
                    height = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(28, 2)) & 0x3FFF;
                    return width > 0 && height > 0;
                }
            }

            // JPEG: scan SOF markers
            if (read >= 3 && span[0] == 0xFF && span[1] == 0xD8)
            {
                fs.Position = 2;
                Span<byte> seg = stackalloc byte[9];
                while (fs.Position < fs.Length)
                {
                    int b = fs.ReadByte();
                    if (b < 0) break;
                    if (b != 0xFF) continue;

                    int marker;
                    do
                    {
                        marker = fs.ReadByte();
                    } while (marker == 0xFF);
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;

                    if (marker is >= 0xD0 and <= 0xD7 or 0x01)
                        continue;

                    if (fs.Read(seg[..2]) < 2) break;
                    int segLen = BinaryPrimitives.ReadUInt16BigEndian(seg[..2]);
                    if (segLen < 2) break;

                    bool isSof = marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC);
                    if (isSof)
                    {
                        if (fs.Read(seg[..5]) < 5) break;
                        height = BinaryPrimitives.ReadUInt16BigEndian(seg.Slice(1, 2));
                        width = BinaryPrimitives.ReadUInt16BigEndian(seg.Slice(3, 2));
                        return width > 0 && height > 0;
                    }

                    long nextPos = fs.Position + (segLen - 2);
                    if (nextPos >= fs.Length) break;
                    fs.Position = nextPos;
                }
            }
        }
        catch { }

        return false;
    }
}
