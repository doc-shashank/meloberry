namespace Meloberry.Infrastructure.WebApp;

internal sealed record WebRenderContext(
    Func<string?, string?>? AssetUrlRewriter = null,
    string? MathStylesheetHref = null,
    string? MathScriptHref = null)
{
    public static WebRenderContext Default { get; } = new(
        AssetUrlRewriter: null,
        MathStylesheetHref: "katex/katex.min.css",
        MathScriptHref: "katex/katex.min.js");
}
