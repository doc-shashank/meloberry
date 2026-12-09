using Meloberry.Application.Layouts;

namespace Meloberry.Infrastructure.WebApp;

public sealed class WebAppPreviewAssetsProvider : ILayoutPreviewAssetsProvider
{
    public string BuildEditorCss() => WebAppSharedStyles.BuildEditorCss();
    public string BuildEditorCoreJs() => WebAppSharedStyles.BuildEditorCoreJs();
}
