using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed record NativeLinksExtensionModel(
    IReadOnlyDictionary<string, LinkCardRenderModel>? LinkCards = null,
    IReadOnlyDictionary<string, SessionPreviewSidecarModel>? ExternalPreviews = null);

internal sealed class NativeLinksFeature : IWebAppFeature
{
    public static NativeLinksFeature Instance { get; } = new();
    public string Id => "native-links";
    public int Order => 20;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("links", "auxiliary", f => f.HasCapability(WebCapabilities.NativeLinks), WebAppRuntimeAssetLoader.Load("auxiliary", "links.css"), WebAppRuntimeAssetLoader.Load("features", "links.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.NativeLinks);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context) =>
        slot == WebHtmlSlot.Popovers
            ? "  <div id=\"linkPreviewPopover\" class=\"mby-link-popover hidden\" role=\"dialog\" aria-live=\"polite\"></div>"
            : null;

    public object? BuildPayloadExtension(WebPayloadExtensionInput input, WebFeatureContext context)
    {
        var hasCards = input.LinkCards is { Count: > 0 };
        var hasPreviews = input.ExternalPreviews is { Count: > 0 };
        if (!hasCards && !hasPreviews)
            return null;

        return new NativeLinksExtensionModel(
            hasCards ? input.LinkCards : null,
            hasPreviews ? input.ExternalPreviews : null);
    }
}
