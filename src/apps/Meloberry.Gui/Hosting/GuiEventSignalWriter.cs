using Meloberry.Application.AgentBridge;
using Meloberry.Infrastructure.AgentBridge;

namespace Meloberry.Gui.Hosting;

public sealed class GuiEventSignalWriter(FileBuildSignalWriter fileSignalWriter) : IBuildSignalWriter
{
    public Task<string> WriteWebAppBuiltSignalAsync(BuildSignalRequest request, CancellationToken cancellationToken = default)
    {
        var effectiveSource = string.IsNullOrWhiteSpace(request.Source) ? "gui" : request.Source;
        return fileSignalWriter.WriteWebAppBuiltSignalAsync(
            request with { Source = effectiveSource },
            cancellationToken);
    }

    public Task<string> WriteDraftUpdatedSignalAsync(DraftSignalRequest request, CancellationToken cancellationToken = default)
    {
        var effectiveSource = string.IsNullOrWhiteSpace(request.Source) ? "gui" : request.Source;
        return fileSignalWriter.WriteDraftUpdatedSignalAsync(
            request with { Source = effectiveSource },
            cancellationToken);
    }

    public Task<string> WriteAssetsUpdatedSignalAsync(AssetsSignalRequest request, CancellationToken cancellationToken = default)
    {
        var effectiveSource = string.IsNullOrWhiteSpace(request.Source) ? "gui" : request.Source;
        return fileSignalWriter.WriteAssetsUpdatedSignalAsync(
            request with { Source = effectiveSource },
            cancellationToken);
    }
}
