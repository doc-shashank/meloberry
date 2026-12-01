using Meloberry.Domain.Common;

namespace Meloberry.Application.Abstractions;

public interface ILocalWebServerHandle : IAsyncDisposable
{
    Uri BaseUrl { get; }
    string RootPath { get; }
    Task Completion { get; }
}

public sealed record LiveAnalysisCapturedEvent(SavedAnalysisFiles Files);

public sealed record LayoutTargetResolution(string InitialComponent, string DefaultProfile);

public interface ILocalWebHost
{
    Task<Result<ILocalWebServerHandle>> StartWebAppPreviewAsync(
        string directoryPath,
        bool exitAfterFirstAnalysis = false,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured = null,
        CancellationToken cancellationToken = default);

    Task<Result<ILocalWebServerHandle>> StartLayoutEditorAsync(
        string targetComponent,
        CancellationToken cancellationToken = default);

    Uri ReserveEphemeralPreviewUri();

    Result<LayoutTargetResolution> ResolveLayoutTarget(string rawTarget);
}

public enum ViewerTargetKind { WebAppDirectory, Mbypkg }

public sealed record ViewerSessionInfo(
    Uri Url,
    string Title,
    ViewerTargetKind TargetKind,
    string SourcePath,
    string ServedRootPath,
    bool IsEphemeral);

public interface IViewerSessionManager : IAsyncDisposable, IDisposable
{
    ViewerSessionInfo? ActiveSession { get; }

    Task<ViewerSessionInfo> SetActiveAsync(
        ILocalWebServerHandle serverHandle,
        ViewerSessionInfo sessionInfo,
        string? ephemeralTempDirectory = null,
        CancellationToken cancellationToken = default);

    Task<bool> CloseAsync(CancellationToken cancellationToken = default);
}
