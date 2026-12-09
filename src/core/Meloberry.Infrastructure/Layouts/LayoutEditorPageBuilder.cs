using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Infrastructure.ContentSpecs;

namespace Meloberry.Infrastructure.Layouts;

/// <summary>
/// Generates the canvas-first, direct-manipulation Layout Editor served by <c>mby layout edit</c>
/// and Desktop Studio (<see cref="LayoutEditorTransportMode.HostBridge"/>).
/// Reuses <see cref="ILayoutPreviewAssetsProvider"/> so previewed cards match <c>mby build</c> 1:1.
/// </summary>
public sealed class LayoutEditorPageBuilder(
    ILayoutPreviewAssetsProvider previewAssetsProvider,
    ISpecIconProvider? specIconProvider = null) : ILayoutEditorPageBuilder
{
    private const string HtmlResourceName = "Meloberry.Infrastructure.Layouts.Assets.LayoutEditor.editor.html";
    private const string CssResourceName = "Meloberry.Infrastructure.Layouts.Assets.LayoutEditor.editor.css";
    private const string JsResourceName = "Meloberry.Infrastructure.Layouts.Assets.LayoutEditor.editor.js";

    private static readonly Lazy<string> EditorHtmlTemplate = new(() => LoadEmbeddedResource(HtmlResourceName));
    private static readonly Lazy<string> EditorCss = new(() => LoadEmbeddedResource(CssResourceName));
    private static readonly Lazy<string> EditorJs = new(() => LoadEmbeddedResource(JsResourceName));

    private readonly ISpecIconProvider _specIconProvider = specIconProvider ?? new EmbeddedSpecIconProvider();

    public string BuildHtml(
        string initialComponent,
        HostMetadata toolMetadata,
        string? csrfToken = null,
        LayoutEditorTransportMode transportMode = LayoutEditorTransportMode.Http,
        string? appTheme = null)
    {
        var encodedInitial = JsonSerializer.Serialize(initialComponent);
        var encodedCsrf = JsonSerializer.Serialize(csrfToken ?? string.Empty);
        var encodedTransport = JsonSerializer.Serialize(transportMode == LayoutEditorTransportMode.HostBridge ? "bridge" : "http");
        var encodedSpecIcons = JsonSerializer.Serialize(_specIconProvider.GetIcons());
        var resolvedAppTheme = string.IsNullOrWhiteSpace(appTheme) ? "berry" : appTheme.Trim().ToLowerInvariant();
        if (resolvedAppTheme is not ("berry" or "light" or "dark" or "paper")) resolvedAppTheme = "berry";
        var encodedTitleVersion = WebUtility.HtmlEncode($"{toolMetadata.ExecutableName} v{toolMetadata.Version}");
        var encodedGeneratorMeta = WebUtility.HtmlEncode($"{toolMetadata.ProductName} ({toolMetadata.ExecutableName}) {toolMetadata.Version}");
        var titleBrandHtml = transportMode == LayoutEditorTransportMode.Http
            ? """<span class="ed-title">Meloberry Layout Editor</span>"""
            : string.Empty;
        var themeControlHtml = transportMode == LayoutEditorTransportMode.Http
            ? """
        <div class="ed-inline-ctrl">
          <span>Theme:</span>
          <div id="themeSeg" class="ed-seg-group" role="group" aria-label="Theme mode">
            <button type="button" class="ed-seg-btn" data-theme-val="berry">Berry</button>
            <button type="button" class="ed-seg-btn" data-theme-val="light">Light</button>
            <button type="button" class="ed-seg-btn" data-theme-val="dark">Dark</button>
            <button type="button" class="ed-seg-btn" data-theme-val="paper">Paper</button>
          </div>
        </div>
"""
            : string.Empty;

        return EditorHtmlTemplate.Value
            .Replace("__APP_THEME__", resolvedAppTheme, StringComparison.Ordinal)
            .Replace("__GENERATOR_META__", encodedGeneratorMeta, StringComparison.Ordinal)
            .Replace("__TITLE_VERSION__", encodedTitleVersion, StringComparison.Ordinal)
            .Replace("/*!__SHARED_EDITOR_CSS__*/", previewAssetsProvider.BuildEditorCss(), StringComparison.Ordinal)
            .Replace("/*!__EDITOR_CSS__*/", EditorCss.Value.TrimEnd('\r', '\n'), StringComparison.Ordinal)
            .Replace("__TITLE_BRAND_HTML__", titleBrandHtml, StringComparison.Ordinal)
            .Replace("__THEME_CONTROL_HTML__", themeControlHtml, StringComparison.Ordinal)
            .Replace("/*!__SHARED_EDITOR_JS__*/", previewAssetsProvider.BuildEditorCoreJs(), StringComparison.Ordinal)
            .Replace("__INITIAL_COMPONENT__", encodedInitial, StringComparison.Ordinal)
            .Replace("__EDITOR_CSRF_TOKEN__", encodedCsrf, StringComparison.Ordinal)
            .Replace("__TRANSPORT_MODE__", encodedTransport, StringComparison.Ordinal)
            .Replace("__SPEC_ICONS__", encodedSpecIcons, StringComparison.Ordinal)
            .Replace("/*!__EDITOR_JS__*/", EditorJs.Value.TrimEnd('\r', '\n'), StringComparison.Ordinal);
    }

    private static string LoadEmbeddedResource(string resourceName)
    {
        using var stream = typeof(LayoutEditorPageBuilder).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
