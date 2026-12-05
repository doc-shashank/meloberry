using System.Threading.Channels;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Drafts;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Gui.Bridge;

public sealed class WorkspaceEventBridge : IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IWebMessageTransport _transport;
    private readonly IDisposable _draftSubscription;
    private readonly IDisposable _webAppSubscription;
    private readonly IDisposable _assetsSubscription;
    private readonly Channel<DraftUpdatedEvent> _externalChannel = Channel.CreateUnbounded<DraftUpdatedEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly object _ctsGate = new();
    private bool _ctsDisposed;
    private readonly object _idleGate = new();
    private int _pendingExternalCount;
    private TaskCompletionSource? _idleTcs;
    private int _disposed;

    public WorkspaceEventBridge(
        IWorkspaceEventBus eventBus,
        IWebMessageTransport transport,
        IServiceScopeFactory scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(scopeFactory);

        _transport = transport;
        _scopeFactory = scopeFactory;
        _draftSubscription = eventBus.SubscribeDraftUpdated(OnDraftUpdated);
        _webAppSubscription = eventBus.SubscribeWebAppBuilt(OnWebAppBuilt);
        _assetsSubscription = eventBus.SubscribeAssetsUpdated(OnAssetsUpdated);
        _ = Task.Run(ProcessExternalDraftUpdatesAsync);
    }

    public Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        Task waitTask;
        lock (_idleGate)
        {
            if (_pendingExternalCount == 0)
                return Task.CompletedTask;

            _idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waitTask = _idleTcs.Task;
        }

        return waitTask.WaitAsync(cancellationToken);
    }

    private void OnWebAppBuilt(WebAppBuiltEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _transport.PostEvent("workspace.webappBuilt", evt);
    }

    private void OnAssetsUpdated(WorkspaceAssetsUpdatedEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _transport.PostEvent("workspace.assetsUpdated", new
        {
            workspacePath = evt.WorkspacePath,
            changedPaths = evt.ChangedRelativePaths,
            source = evt.Source
        });
    }

    private void OnDraftUpdated(DraftUpdatedEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (string.Equals(evt.Source, "gui", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(evt.WorkspacePath))
        {
            PostDraftUpdatedEvent(evt, null);
            return;
        }

        lock (_idleGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _pendingExternalCount++;
            _idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (!_externalChannel.Writer.TryWrite(evt))
        {
            DecrementPendingExternal();
        }
    }

    private async Task ProcessExternalDraftUpdatesAsync()
    {
        try
        {
            await foreach (var evt in _externalChannel.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        var refreshedDraft = await TryLoadDraftSnapshotAsync(evt.WorkspacePath, _cts.Token);
                        if (Volatile.Read(ref _disposed) == 0)
                            PostDraftUpdatedEvent(evt, refreshedDraft);
                    }
                }
                finally
                {
                    DecrementPendingExternal();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            TaskCompletionSource? tcs;
            lock (_idleGate)
            {
                _pendingExternalCount = 0;
                tcs = _idleTcs;
                _idleTcs = null;
            }
            tcs?.TrySetResult();

            lock (_ctsGate)
            {
                if (!_ctsDisposed)
                {
                    _ctsDisposed = true;
                    _cts.Dispose();
                }
            }
        }
    }

    private void PostDraftUpdatedEvent(DraftUpdatedEvent evt, WorkspaceDraftSnapshot? refreshedDraft)
    {
        _transport.PostEvent("workspace.draftUpdated", new
        {
            workspacePath = evt.WorkspacePath,
            op = evt.Op,
            summary = evt.Summary,
            targetComponentId = evt.TargetComponentId,
            targetSpecId = evt.TargetSpecId,
            source = evt.Source,
            signalPath = evt.SignalPath,
            draft = refreshedDraft
        });
    }

    private async Task<WorkspaceDraftSnapshot?> TryLoadDraftSnapshotAsync(string workspacePath, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
            var res = await getDraft.HandleAsync(new GetDraftQuery(workspacePath), cancellationToken);
            return res.IsSuccess ? res.Value.Draft : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private void DecrementPendingExternal()
    {
        TaskCompletionSource? tcs = null;
        lock (_idleGate)
        {
            if (_pendingExternalCount > 0)
                _pendingExternalCount--;

            if (_pendingExternalCount == 0 && _idleTcs is not null)
            {
                tcs = _idleTcs;
                _idleTcs = null;
            }
        }

        tcs?.TrySetResult();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _draftSubscription.Dispose();
        _webAppSubscription.Dispose();
        _assetsSubscription.Dispose();

        lock (_ctsGate)
        {
            if (!_ctsDisposed)
            {
                try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        _externalChannel.Writer.TryComplete();
    }
}
