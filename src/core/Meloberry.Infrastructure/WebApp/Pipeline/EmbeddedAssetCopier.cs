using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal static partial class EmbeddedAssetCopier
{
    [GeneratedRegex(@"url\(\s*[""']?(?:fonts/)?(?<file>KaTeX_[^""')\s]+\.woff2)[""']?\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex KatexFontUrlRegex();

    internal static Func<string?, string?> BuildInlineDataUriRewriter(string storageDirectory)
    {
        var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return rawPath =>
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return rawPath;
            if (rawPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return rawPath;
            }

            if (!PathConfinement.TryResolveInside(storageDirectory, rawPath, out var fullSrc) || !File.Exists(fullSrc))
                return rawPath;

            var key = Path.GetFullPath(fullSrc);
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var bytes = File.ReadAllBytes(key);
            var mime = InferImageMimeType(key, bytes);
            var dataUri = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            cache[key] = dataUri;
            return dataUri;
        };
    }

    internal static string InferImageMimeType(string filePath, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return "image/gif";
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[8] == (byte)'W' && bytes[9] == (byte)'E')
            return "image/webp";
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return "image/bmp";

        return MediaAssetTypes.GetMimeType(filePath);
    }

    internal static string LoadEmbeddedKatexText(string fileName)
    {
        var asm = typeof(EmbeddedAssetCopier).Assembly;
        using var stream = asm.GetManifestResourceStream($"Meloberry.Infrastructure.Web.Assets.katex.{fileName}")
            ?? throw new InvalidOperationException($"Missing embedded KaTeX asset '{fileName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static string LoadEmbeddedMiniSearchText()
    {
        var asm = typeof(EmbeddedAssetCopier).Assembly;
        using var stream = asm.GetManifestResourceStream("Meloberry.Infrastructure.Web.Assets.minisearch.minisearch.min.js")
            ?? throw new InvalidOperationException("Missing embedded MiniSearch asset 'minisearch.min.js'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static string BuildInlinedKatexCss()
    {
        var css = LoadEmbeddedKatexText("katex.min.css");
        var asm = typeof(EmbeddedAssetCopier).Assembly;
        var fontCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        return KatexFontUrlRegex().Replace(css, match =>
        {
            var fileName = match.Groups["file"].Value;
            if (!fontCache.TryGetValue(fileName, out var dataUri))
            {
                var resName = $"Meloberry.Infrastructure.Web.Assets.katex.fonts.{fileName}";
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream is null)
                    return match.Value;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                dataUri = $"url(data:font/woff2;base64,{Convert.ToBase64String(ms.ToArray())})";
                fontCache[fileName] = dataUri;
            }
            return dataUri;
        });
    }

    internal static async Task CopyEmbeddedKatexAssetsAsync(string outDir, CancellationToken ct)
    {
        const string rootPrefix = "Meloberry.Infrastructure.Web.Assets.katex.";
        const string fontPrefix = rootPrefix + "fonts.";
        var katexDir = Path.Combine(outDir, "katex");
        var fontsDir = Path.Combine(katexDir, "fonts");
        Directory.CreateDirectory(fontsDir);

        var copiedFontFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var asm = typeof(EmbeddedAssetCopier).Assembly;
        foreach (var resName in asm.GetManifestResourceNames())
        {
            if (!resName.StartsWith(rootPrefix, StringComparison.Ordinal))
                continue;

            string destPath;
            if (resName.StartsWith(fontPrefix, StringComparison.Ordinal))
            {
                var fontFile = resName[fontPrefix.Length..];
                copiedFontFiles.Add(fontFile);
                destPath = Path.Combine(fontsDir, fontFile);
            }
            else
            {
                destPath = Path.Combine(katexDir, resName[rootPrefix.Length..]);
            }

            await using var src = asm.GetManifestResourceStream(resName)!;
            await using var dst = File.Create(destPath);
            await src.CopyToAsync(dst, ct);
        }

        if (Directory.Exists(fontsDir))
        {
            foreach (var existingFont in Directory.GetFiles(fontsDir))
            {
                if (!copiedFontFiles.Contains(Path.GetFileName(existingFont)))
                    File.Delete(existingFont);
            }
        }
    }

    internal static async Task CopyEmbeddedMiniSearchAssetAsync(string outDir, CancellationToken ct)
    {
        const string resName = "Meloberry.Infrastructure.Web.Assets.minisearch.minisearch.min.js";
        var miniDir = Path.Combine(outDir, "minisearch");
        Directory.CreateDirectory(miniDir);
        var destPath = Path.Combine(miniDir, "minisearch.min.js");
        var asm = typeof(EmbeddedAssetCopier).Assembly;
        await using var src = asm.GetManifestResourceStream(resName)
            ?? throw new InvalidOperationException("Missing embedded MiniSearch asset 'minisearch.min.js'.");
        await using var dst = File.Create(destPath);
        await src.CopyToAsync(dst, ct);
    }
}
