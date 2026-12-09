using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;

namespace Meloberry.Application.Drafting;

internal static class DraftSignalPublisher
{
    public static async Task<string?> PublishAsync(
        IBuildSignalWriter? signalWriter,
        ISignalPolicy? signalPolicy,
        IWorkspaceEventBus? eventBus,
        string workspaceDirectory,
        string op,
        string summary,
        string? targetComponentId = null,
        string? targetSpecId = null,
        string? source = "cli",
        bool emitSignal = false,
        bool suppressSignal = false,
        string? signalDirectory = null,
        IReadOnlyList<string>? changedIds = null,
        bool publishBusEvent = true,
        CancellationToken cancellationToken = default)
    {
        var normalizedSource = string.IsNullOrWhiteSpace(source) ? "cli" : source.Trim();
        string? signalPath = null;
        bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
        bool shouldEmit = !suppressSignal && (emitSignal || !string.IsNullOrWhiteSpace(signalDirectory) || autoSignal);
        if (shouldEmit && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: workspaceDirectory,
                    Op: op,
                    Summary: summary,
                    TargetComponentId: targetComponentId,
                    TargetSpecId: targetSpecId,
                    Source: normalizedSource,
                    SignalDirectory: string.IsNullOrWhiteSpace(signalDirectory)
                        ? (signalPolicy?.DefaultSignalDirectory ?? workspaceDirectory)
                        : signalDirectory,
                    ChangedIds: changedIds),
                cancellationToken);
        }

        if (publishBusEvent)
        {
            eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
                WorkspacePath: workspaceDirectory,
                Op: op,
                Summary: summary,
                TargetComponentId: targetComponentId,
                TargetSpecId: targetSpecId,
                Source: normalizedSource,
                SignalPath: signalPath));
        }

        return signalPath;
    }
}
