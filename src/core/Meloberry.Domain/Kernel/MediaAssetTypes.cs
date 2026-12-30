namespace Meloberry.Domain.Kernel;

/// <summary>
/// Canonical media file extension allowlists and MIME-type resolution shared across
/// WebView hosting, local HTTP serving, .mbypkg packaging, WebApp generation, and authoring.
/// </summary>
public static class MediaAssetTypes
{
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"
    };

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2",
        [".woff"] = "font/woff",
        [".ttf"] = "font/ttf",
        [".pdf"] = "application/pdf",
        [".md"] = "text/plain; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8"
    };

    public static bool IsImageExtension(string? pathOrExtension)
    {
        var ext = NormalizeExtension(pathOrExtension);
        return ext.Length > 0 && ImageExtensions.Contains(ext);
    }

    public static string GetMimeType(string? pathOrExtension)
    {
        var ext = NormalizeExtension(pathOrExtension);
        return ext.Length > 0 && MimeTypes.TryGetValue(ext, out var mime)
            ? mime
            : "application/octet-stream";
    }

    private static string NormalizeExtension(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension))
            return string.Empty;

        var trimmed = pathOrExtension.Trim();
        if (trimmed.StartsWith('.') && !trimmed.Contains('/') && !trimmed.Contains('\\'))
            return trimmed;

        return Path.GetExtension(trimmed);
    }
}
