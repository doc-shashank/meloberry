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
    }

    private void OnWebAppBuilt(WebAppBuiltEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _transport.PostEvent("workspace.webappBuilt", evt);
    }

    private void OnDraftUpdated(DraftUpdatedEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        WorkspaceDraftSnapshot? refreshedDraft = null;
        if (!string.Equals(evt.Source, "gui", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(evt.WorkspacePath))
        {
            refreshedDraft = TryLoadDraftSnapshot(evt.WorkspacePath);
        }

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

    private WorkspaceDraftSnapshot? TryLoadDraftSnapshot(string workspacePath)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var scope = _scopeFactory.CreateScope();
                var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
                var res = await getDraft.HandleAsync(new GetDraftQuery(workspacePath));
                return res.IsSuccess ? res.Value.Draft : null;
            }).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _draftSubscription.Dispose();
        _webAppSubscription.Dispose();
    }
}
