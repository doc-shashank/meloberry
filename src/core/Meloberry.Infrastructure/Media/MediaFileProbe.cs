using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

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

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex(@"<\s*(?:script|foreignObject)\b|\bon[a-z]+\s*=|(?:javascript|vbscript)\s*:|data\s*:\s*text/html", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DangerousSvgRegex();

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

        if (bytes.Length >= 4 && !bytes.Contains((byte)0))
        {
            try
            {
                var fullText = StrictUtf8.GetString(bytes).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                var probe = fullText.Length > 1024 ? fullText[..1024] : fullText;
                if ((probe.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                     (probe.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                      probe.Contains("<svg", StringComparison.OrdinalIgnoreCase))) &&
                    !DangerousSvgRegex().IsMatch(fullText))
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

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            switch (expectedExtension.Trim().ToLowerInvariant())
            {
                case ".png":
                {
                    // Minimum valid PNG: 8-byte signature + 25-byte IHDR chunk + at least one trailing chunk
                    if (fs.Length < 45)
                        return false;
                    Span<byte> buf = stackalloc byte[24];
                    if (fs.Read(buf) < 24)
                        return false;
                    int ihdrLen = BinaryPrimitives.ReadInt32BigEndian(buf.Slice(8, 4));
                    if (ihdrLen != 13 || buf[12] != (byte)'I' || buf[13] != (byte)'H' || buf[14] != (byte)'D' || buf[15] != (byte)'R')
                        return false;
                    return true;
                }
                case ".jpg":
                case ".jpeg":
                    return fs.Length >= 24;
                case ".gif":
                    return fs.Length >= 14;
                case ".bmp":
                {
                    if (fs.Length < 26)
                        return false;
                    Span<byte> buf = stackalloc byte[18];
                    if (fs.Read(buf) < 18)
                        return false;
                    int dibSize = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(14, 4));
                    return dibSize >= 12;
                }
                case ".webp":
                    return fs.Length >= 30;
                default:
                    return true;
            }
        }
        catch
        {
            return false;
        }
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
