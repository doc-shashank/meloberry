using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed record WebPayloadExtensionInput(
    IReadOnlyDictionary<string, LinkCardRenderModel>? LinkCards = null,
    IReadOnlyDictionary<string, SessionPreviewSidecarModel>? ExternalPreviews = null);

internal interface IWebAppFeature
{
    string Id { get; }

    int Order => 100;

    bool IsEnabled(WebFeatureContext context);

    IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => [];

    IReadOnlyList<WebSvgSymbol> GetSvgSymbols(WebFeatureContext context) => [];

    string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context) => null;

    object? BuildPayloadExtension(WebPayloadExtensionInput input, WebFeatureContext context) => null;
}
