using System.Security.Cryptography.X509Certificates;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;

namespace Meloberry.Application.LanSync;

public sealed record LanSyncStartOptions(
    string? BindAddress = null,
    int Port = 0,
    bool EnableMdns = true,
    string? ServerName = null);

public sealed record LanSyncHostStatus(
    bool IsRunning,
    bool Enabled,
    int Port,
    string BindAddress,
    IReadOnlyList<string> LanAddresses,
    string ServerName,
    string CertFingerprintSha256,
    string? LastError = null);

public sealed record PairingExchangeResult(
    PairedCompanionDevice Device,
    string BearerToken,
    string ServerName,
    string CertFingerprintSha256);

public sealed record LanCatalogSessionDto(
    string SessionId,
    string Name,
    string? Description,
    string Subject,
    string Topic,
    int ArticleCount,
    int QuestionCount,
    DateTimeOffset? UpdatedAtUtc,
    string ContentHashSha256);

public sealed record LanCatalogResponse(
    IReadOnlyList<LanCatalogSessionDto> Sessions,
    DateTimeOffset GeneratedAtUtc);

public sealed record LanPackageStreamResult(
    string FilePath,
    string FileName,
    string ETag,
    long ByteLength,
    bool DeleteAfterSend = false);

public sealed record LanPingResponse(
    string ServerName,
    string AppVersion,
    int DueCount,
    long PendingSyncEpoch);

public sealed record LanTelemetryItemResult(
    string WorkspaceId,
    string CompletedAtUtc,
    bool AlreadyIngested,
    int CardsUpdated,
    int SlidesSkipped,
    int ReconciledRefKeys,
    bool ScheduleModified,
    string? Error = null);

public sealed record LanTelemetryBatchResponse(
    IReadOnlyList<LanTelemetryItemResult> Results,
    int TotalIngested,
    int TotalAlreadyIngested,
    int DueCount,
    int TotalTrackedCards);

public sealed record LanExamTargetDeleteResponse(
    string WorkspaceId,
    bool Deleted);

public interface ILanSyncDeviceStore
{
    Task<LanSyncConfiguration> GetConfigurationAsync(CancellationToken cancellationToken = default);
    Task SaveConfigurationAsync(LanSyncConfiguration config, CancellationToken cancellationToken = default);
    Task<PairedCompanionDevice> RegisterDeviceAsync(string deviceName, string platform, string plaintextBearerToken, CancellationToken cancellationToken = default);
    Task<PairedCompanionDevice?> ValidateTokenAsync(string plaintextBearerToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PairedCompanionDevice>> ListDevicesAsync(bool includeRevoked = false, CancellationToken cancellationToken = default);
    Task<bool> RevokeDeviceAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface ILanSyncCertificateProvider
{
    Task<X509Certificate2> GetOrCreateCertificateAsync(CancellationToken cancellationToken = default);
    Task<string> GetFingerprintSha256Async(CancellationToken cancellationToken = default);
}

public interface ILanSyncPairingTicketStore
{
    void SetActiveTicket(PairingTicket ticket);
    PairingTicket? GetActiveTicket();
    Result<PairingTicket> TryConsumePin(string pin, DateTimeOffset nowUtc);
}

public interface ILanSyncHostService
{
    LanSyncHostStatus CurrentStatus { get; }
    Task<Result<LanSyncHostStatus>> StartAsync(LanSyncStartOptions? options = null, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IMdnsAdvertiser
{
    bool IsAdvertising { get; }
    void Start(int port, string serverName, string certFingerprintSha256, IReadOnlyList<string> ipv4Addresses);
    void Stop();
}

public interface ILanSyncOrchestrator
{
    Task<Result<LanPingResponse>> GetPingAsync(CancellationToken cancellationToken = default);
    Task<Result<LanCatalogResponse>> GetCatalogAsync(CancellationToken cancellationToken = default);
    Task<Result<LanPackageStreamResult>> ExportSessionPackageAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<Result<string>> GetReviewDashboardJsonAsync(string? workspaceId, int? windowDays, CancellationToken cancellationToken = default);
    Task<Result<LanPackageStreamResult>> BuildAndExportReviewDeckAsync(string mode, int limit, string? workspaceId, bool leechesOnly, CancellationToken cancellationToken = default);
    Task<Result<LanTelemetryBatchResponse>> IngestTelemetryBatchJsonAsync(string rawRequestBodyJson, CancellationToken cancellationToken = default);
    Task<Result<string>> UpsertExamTargetJsonAsync(string workspaceId, string rawRequestBodyJson, CancellationToken cancellationToken = default);
    Task<Result<LanExamTargetDeleteResponse>> DeleteExamTargetAsync(string workspaceId, CancellationToken cancellationToken = default);
}
