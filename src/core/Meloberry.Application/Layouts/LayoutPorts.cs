using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Layouts;

public sealed record LayoutTargetResolution(string InitialComponent, string DefaultProfile);

public interface ILayoutEditorHost
{
    Result<LayoutTargetResolution> ResolveLayoutTarget(string rawTarget);

    Uri ReserveEphemeralPreviewUri();

    Task<Result<ILocalWebServerHandle>> StartLayoutEditorAsync(
        string targetComponent,
        CancellationToken cancellationToken = default);
}

public interface ILayoutRepository
{
    Task<IReadOnlyDictionary<string, LayoutProfile>> GetAllProfilesAsync(CancellationToken cancellationToken = default);
    Task SaveProfilesAsync(IReadOnlyCollection<LayoutProfile> profiles, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(string targetType, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public enum LayoutEditorTransportMode { Http, HostBridge }

public interface ILayoutEditorPageBuilder
{
    string BuildHtml(
        string initialComponent,
        HostMetadata toolMetadata,
        string? csrfToken = null,
        LayoutEditorTransportMode transportMode = LayoutEditorTransportMode.Http,
        string? appTheme = null);
}

public interface ILayoutPreviewAssetsProvider
{
    string BuildEditorCss();
    string BuildEditorCoreJs();
}
