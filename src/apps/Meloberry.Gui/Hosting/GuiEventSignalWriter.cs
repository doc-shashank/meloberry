using Meloberry.Application.Abstractions;
using Meloberry.Gui.Bridge;

namespace Meloberry.Gui.Hosting;

public sealed class GuiEventSignalWriter(
    IWebMessageTransport transport,
    IWorkspaceEventBus eventBus) : IBuildSignalWriter
{
    public Task<string> WriteWebAppBuiltSignalAsync(BuildSignalRequest request, CancellationToken cancellationToken = default)
    {
        var evt = new WebAppBuiltEvent(
            request.WorkspaceId,
            request.StorageDirectory,
            request.WebOutputDirectory,
            request.Title,
            SignalPath: "in-memory://gui-event");

        eventBus.PublishWebAppBuilt(evt);
        transport.PostEvent("workspace.webappBuilt", evt);
        return Task.FromResult(evt.SignalPath!);
    }

    public Task<string> WriteDraftUpdatedSignalAsync(DraftSignalRequest request, CancellationToken cancellationToken = default)
    {
        var evt = new DraftUpdatedEvent(
            request.WorkspacePath,
            request.Op,
            request.Summary,
            request.TargetComponentId,
            request.TargetSpecId,
            request.Source,
            SignalPath: "in-memory://gui-event");

        eventBus.PublishDraftUpdated(evt);
        transport.PostEvent("workspace.draftUpdated", evt);
        return Task.FromResult(evt.SignalPath!);
    }
}
