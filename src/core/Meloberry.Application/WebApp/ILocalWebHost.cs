using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.WebApp;

public sealed record LiveAnalysisCapturedEvent(CapturedAnalysisResult Files);

public interface ILocalWebHost
{
    Task<Result<ILocalWebServerHandle>> StartWebAppPreviewAsync(
        string directoryPath,
        bool exitAfterFirstAnalysis = false,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured = null,
        CancellationToken cancellationToken = default);

    Uri ReserveEphemeralPreviewUri();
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
    Task<ViewerSessionInfo> SetActiveAsync(
        ILocalWebServerHandle serverHandle,
        ViewerSessionInfo sessionInfo,
        string? ephemeralTempDirectory = null,
        CancellationToken cancellationToken = default);

    Task<bool> CloseAsync(CancellationToken cancellationToken = default);
}
