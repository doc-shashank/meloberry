using Meloberry.Application.Layouts;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.Orchestration;

public sealed record GetSessionCanvasHtmlQuery(
    string? SessionId = null,
    string? WorkspacePath = null,
    string? ComponentId = null,
    string? QuestionSpecId = null,
    string? AppTheme = null);

public sealed record GetSessionCanvasHtmlResult(
    string Html,
    string ActiveComponentId,
    string? ActiveQuestionSpecId);

public sealed class GetSessionCanvasHtmlHandler(
    GetSessionEditorHandler getSessionEditorHandler,
    ILayoutRepository layoutRepository,
    IDraftCanvasPageBuilder canvasPageBuilder,
    IAssetUrlResolver? assetUrlResolver = null)
{
    public async Task<Result<GetSessionCanvasHtmlResult>> HandleAsync(
        GetSessionCanvasHtmlQuery query,
        CancellationToken cancellationToken = default)
    {
        var editorRes = await getSessionEditorHandler.HandleAsync(
            new GetSessionEditorQuery(query.SessionId, query.WorkspacePath),
            cancellationToken);
        if (!editorRes.IsSuccess) return editorRes.Error!;

        var snapshot = editorRes.Value.Session;
        var workspaceDir = editorRes.Value.WorkspacePath;
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);

        var activeComponents = snapshot.Components ?? [];
        SessionEditorComponent? activeComp = null;
        if (!string.IsNullOrWhiteSpace(query.ComponentId))
        {
            activeComp = activeComponents.FirstOrDefault(c =>
                string.Equals(c.Id, query.ComponentId, StringComparison.OrdinalIgnoreCase));
        }
        activeComp ??= activeComponents.FirstOrDefault();

        string activeCompId = activeComp?.Id ?? string.Empty;
        string? activeQuestionSpecId = null;

        if (activeComp is { Kind: ComponentKind.Quiz, OrderedItems.Count: > 0 })
        {
            if (!string.IsNullOrWhiteSpace(query.QuestionSpecId))
            {
                activeQuestionSpecId = activeComp.OrderedItems
                    .FirstOrDefault(s => string.Equals(s.Id, query.QuestionSpecId, StringComparison.OrdinalIgnoreCase))
                    ?.Id;
            }
            activeQuestionSpecId ??= activeComp.OrderedItems[0].Id;
        }

        var canvasModel = ToCanvasDraftModel(workspaceDir, activeComponents);
        var html = await canvasPageBuilder.BuildHtmlAsync(
            canvasModel,
            workspaceDir,
            layouts,
            activeCompId,
            activeQuestionSpecId,
            query.AppTheme,
            assetUrlResolver,
            cancellationToken);
        return Result<GetSessionCanvasHtmlResult>.Success(
            new GetSessionCanvasHtmlResult(html, activeCompId, activeQuestionSpecId));
    }

    private static CanvasDraftModel ToCanvasDraftModel(
        string workspaceDirectory,
        IReadOnlyList<SessionEditorComponent> activeComponents) =>
        new(
            workspaceDirectory,
            activeComponents.Select(c => new CanvasComponentModel(
                c.Id,
                c.Kind == ComponentKind.Quiz,
                c.Title,
                (c.OrderedItems ?? []).Select(s => new CanvasSpecModel(
                    s.Id,
                    s.Topic,
                    s.Subtype,
                    s.Content is null
                        ? null
                        : new CanvasSpecContentModel(
                            Mode: s.Content.Mode switch
                            {
                                SpecContentMode.Data => CanvasContentMode.Data,
                                SpecContentMode.BodyFile => CanvasContentMode.BodyFile,
                                _ => CanvasContentMode.None
                            },
                            Data: s.Content.Data,
                            BodyFile: s.Content.BodyFile))).ToList())).ToList());
}
