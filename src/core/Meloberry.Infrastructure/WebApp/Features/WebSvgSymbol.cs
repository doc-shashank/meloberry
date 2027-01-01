namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed record WebSvgSymbol(
    string Id,
    string ViewBox,
    string InnerMarkup,
    string? ExtraAttributes = null);
