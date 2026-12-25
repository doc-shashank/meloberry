namespace Meloberry.Application.LiveSync;

public sealed record BuildSignalRequest(
    string WorkspaceId,
    string StorageDirectory,
    string WebOutputDirectory,
    string Title,
    string? SignalDirectory = null,
    string? Source = null);

public sealed record DraftSignalRequest(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId = null,
    string? TargetSpecId = null,
    string? Source = null,
    string? SignalDirectory = null,
    IReadOnlyList<string>? ChangedIds = null);

public sealed record AssetsSignalRequest(
    string WorkspacePath,
    IReadOnlyList<string> ChangedRelativePaths,
    string? Source = null,
    string? SignalDirectory = null);

public sealed record StudySessionSignalRequest(
    string WorkspacePath,
    string WorkspaceId,
    string SessionMode,
    double GradedAccuracyPercent,
    int DueCount,
    int LeechCount,
    IReadOnlyList<string>? WeakRefKeys = null,
    string? Source = null,
    string? SignalDirectory = null);

public interface IBuildSignalWriter
{
    Task<string> WriteWebAppBuiltSignalAsync(BuildSignalRequest request, CancellationToken cancellationToken = default);

    Task<string> WriteDraftUpdatedSignalAsync(DraftSignalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);

    Task<string> WriteAssetsUpdatedSignalAsync(AssetsSignalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);

    Task<string> WriteStudySessionCompletedSignalAsync(StudySessionSignalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);
}

public interface ISignalPolicy
{
    bool IsAutoSignalEnabled { get; }
    string? DefaultSignalDirectory { get; }
}

public sealed class DefaultSignalPolicy(bool isAutoSignalEnabled = false, string? defaultSignalDirectory = null) : ISignalPolicy
{
    public bool IsAutoSignalEnabled { get; } = isAutoSignalEnabled;
    public string? DefaultSignalDirectory { get; } = defaultSignalDirectory;
}
