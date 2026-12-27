using System.Text;

namespace Meloberry.Application.Kernel;

public sealed record OpenSourceNoticeLibrary(
    string Name,
    string Version,
    string License,
    string Purpose,
    string Url);

public sealed record OpenSourceNoticeDocument(
    IReadOnlyList<OpenSourceNoticeLibrary> Libraries,
    string NoticeText);

public interface IOpenSourceNoticeProvider
{
    OpenSourceNoticeDocument GetNotice();
}

/// <summary>
/// Loads the canonical repository NOTICE.txt embedded in Meloberry.Application alongside structured
/// attribution metadata for all bundled external open-source libraries.
/// </summary>
public sealed class EmbeddedOpenSourceNoticeProvider : IOpenSourceNoticeProvider
{
    private const string NoticeResourceName = "Meloberry.Application.NOTICE.txt";

    private static readonly IReadOnlyList<OpenSourceNoticeLibrary> BundledLibraries =
    [
        new(
            Name: "SkiaSharp",
            Version: "3.119.4",
            License: "MIT (Skia: BSD-3-Clause)",
            Purpose: "Cross-platform 2D raster imaging, resizing, overlays, label obfuscation, and PNG/JPEG/WebP encoding.",
            Url: "https://github.com/mono/SkiaSharp"),
        new(
            Name: "MiniSearch",
            Version: "7.3.0",
            License: "MIT",
            Purpose: "Client-side offline full-text, prefix, and typo-tolerant fuzzy search in generated WebApps.",
            Url: "https://github.com/lucaong/minisearch"),
        new(
            Name: "KaTeX",
            Version: "0.16.x",
            License: "MIT",
            Purpose: "Offline mathematical typesetting and LaTeX rendering in generated WebApps and Studio previews.",
            Url: "https://github.com/KaTeX/KaTeX"),
        new(
            Name: "Markdig",
            Version: "0.38.0",
            License: "BSD-2-Clause",
            Purpose: "CommonMark-compliant Markdown parsing and HTML rendering for content specs.",
            Url: "https://github.com/xoofx/markdig"),
        new(
            Name: "Microsoft.Data.Sqlite",
            Version: "10.0.13",
            License: "MIT",
            Purpose: "Embedded SQLite persistence for sessions, upload vault, PDF cache, and review schedules.",
            Url: "https://github.com/dotnet/efcore"),
        new(
            Name: "Microsoft.Extensions.DependencyInjection",
            Version: "10.0.12",
            License: "MIT",
            Purpose: "Dependency injection container and service abstractions across Core, CLI, and GUI hosts.",
            Url: "https://github.com/dotnet/runtime"),
        new(
            Name: "Microsoft.ML.OnnxRuntime.Managed",
            Version: "1.20.1",
            License: "MIT",
            Purpose: "Managed ONNX Runtime bindings for on-demand local PDF layout detection inference.",
            Url: "https://github.com/microsoft/onnxruntime"),
        new(
            Name: "Microsoft.Web.WebView2",
            Version: "1.0.4191.47",
            License: "Microsoft WebView2 SDK (BSD-style)",
            Purpose: "Chromium-based Windows WebView2 host powering the Meloberry Studio UI and JSON-RPC bridge.",
            Url: "https://learn.microsoft.com/microsoft-edge/webview2/"),
        new(
            Name: "PDFiumCore",
            Version: "157.0.8100",
            License: "Apache-2.0 / BSD-3-Clause",
            Purpose: "Native PDF page rasterization, text extraction, and layout inspection.",
            Url: "https://github.com/Dtronix/PDFiumCore")
    ];

    private readonly OpenSourceNoticeDocument _cached = new(BundledLibraries, LoadEmbeddedNoticeText());

    public OpenSourceNoticeDocument GetNotice() => _cached;

    private static string LoadEmbeddedNoticeText()
    {
        var asm = typeof(EmbeddedOpenSourceNoticeProvider).Assembly;
        using var stream = asm.GetManifestResourceStream(NoticeResourceName)
            ?? throw new InvalidOperationException($"Missing embedded open-source notice resource '{NoticeResourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Trim();
    }
}
