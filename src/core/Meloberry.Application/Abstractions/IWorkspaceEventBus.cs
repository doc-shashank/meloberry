namespace Meloberry.Application.Abstractions;

public sealed record WebAppBuiltEvent(
    string WorkspaceId,
    string StorageDirectory,
    string WebOutputDirectory,
    string Title,
    string? SignalPath = null,
    string? Source = null);

public sealed record DraftUpdatedEvent(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId = null,
    string? TargetSpecId = null,
    string? Source = null,
    string? SignalPath = null);

public sealed record WorkspaceAssetsUpdatedEvent(
    string WorkspacePath,
    IReadOnlyList<string> ChangedRelativePaths,
    string? Source = null);

public interface IWorkspaceEventBus
{
    IDisposable SubscribeWebAppBuilt(Action<WebAppBuiltEvent> handler);
    IDisposable SubscribeDraftUpdated(Action<DraftUpdatedEvent> handler);
    IDisposable SubscribeAssetsUpdated(Action<WorkspaceAssetsUpdatedEvent> handler);
    void PublishWebAppBuilt(WebAppBuiltEvent evt);
    void PublishDraftUpdated(DraftUpdatedEvent evt);
    void PublishAssetsUpdated(WorkspaceAssetsUpdatedEvent evt);
}

public interface IWorkspaceSignalWatcher : IDisposable
{
    string? WatchedDirectory { get; }
    void Watch(string workspaceDirectory);
    void Stop();
}

public sealed class InMemoryWorkspaceEventBus : IWorkspaceEventBus
{
    private readonly object _gate = new();
    private readonly List<Action<WebAppBuiltEvent>> _webAppBuiltHandlers = [];
    private readonly List<Action<DraftUpdatedEvent>> _draftUpdatedHandlers = [];
    private readonly List<Action<WorkspaceAssetsUpdatedEvent>> _assetsUpdatedHandlers = [];

    public IDisposable SubscribeWebAppBuilt(Action<WebAppBuiltEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _webAppBuiltHandlers.Add(handler);
        return new Subscription(() => { lock (_gate) _webAppBuiltHandlers.Remove(handler); });
    }

    public IDisposable SubscribeDraftUpdated(Action<DraftUpdatedEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _draftUpdatedHandlers.Add(handler);
        return new Subscription(() => { lock (_gate) _draftUpdatedHandlers.Remove(handler); });
    }

    public IDisposable SubscribeAssetsUpdated(Action<WorkspaceAssetsUpdatedEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _assetsUpdatedHandlers.Add(handler);
        return new Subscription(() => { lock (_gate) _assetsUpdatedHandlers.Remove(handler); });
    }

    public void PublishWebAppBuilt(WebAppBuiltEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        Action<WebAppBuiltEvent>[] snapshot;
        lock (_gate) snapshot = [.. _webAppBuiltHandlers];
        foreach (var handler in snapshot) handler(evt);
    }

    public void PublishDraftUpdated(DraftUpdatedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        Action<DraftUpdatedEvent>[] snapshot;
        lock (_gate) snapshot = [.. _draftUpdatedHandlers];
        foreach (var handler in snapshot) handler(evt);
    }

    public void PublishAssetsUpdated(WorkspaceAssetsUpdatedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        Action<WorkspaceAssetsUpdatedEvent>[] snapshot;
        lock (_gate) snapshot = [.. _assetsUpdatedHandlers];
        foreach (var handler in snapshot) handler(evt);
    }

    private sealed class Subscription(Action disposeAction) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                disposeAction();
        }
    }
}
