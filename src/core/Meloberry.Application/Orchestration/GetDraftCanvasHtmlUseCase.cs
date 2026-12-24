using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record GetDraftCanvasHtmlQuery(
    string? WorkspacePath = null,
    string? ComponentId = null,
    string? QuestionSpecId = null,
    string? AppTheme = null);

public sealed record GetDraftCanvasHtmlResult(
    string Html,
    string ActiveComponentId,
    string? ActiveQuestionSpecId);

public sealed class GetDraftCanvasHtmlHandler(
    IDraftRepository draftRepository,
    ILayoutRepository layoutRepository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftCanvasPageBuilder canvasPageBuilder,
    IAssetUrlResolver? assetUrlResolver = null)
{
    public async Task<Result<GetDraftCanvasHtmlResult>> HandleAsync(
        GetDraftCanvasHtmlQuery query,
        CancellationToken cancellationToken = default)
    {
        var workspaceDir = string.IsNullOrWhiteSpace(query.WorkspacePath)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : query.WorkspacePath.Trim();

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(workspaceDir, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;
        var draft = draftRes.Value;
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);

        var activeComponents = draft.Components;
        BlueprintComponent? activeComp = null;
        if (!string.IsNullOrWhiteSpace(query.ComponentId))
        {
            activeComp = activeComponents.FirstOrDefault(c =>
                string.Equals(c.Id, query.ComponentId, StringComparison.OrdinalIgnoreCase));
        }
        activeComp ??= activeComponents.FirstOrDefault();

        string activeCompId = activeComp?.Id ?? string.Empty;
        string? activeQuestionSpecId = null;

        if (activeComp is { Kind: BlueprintComponentKind.Quiz, OrderedItems.Count: > 0 })
        {
            if (!string.IsNullOrWhiteSpace(query.QuestionSpecId))
            {
                activeQuestionSpecId = activeComp.OrderedItems
                    .FirstOrDefault(s => string.Equals(s.Id, query.QuestionSpecId, StringComparison.OrdinalIgnoreCase))
                    ?.Id;
            }
            activeQuestionSpecId ??= activeComp.OrderedItems[0].Id;
        }

        var canvasModel = ToCanvasDraftModel(draft, activeComponents);
        var html = await canvasPageBuilder.BuildHtmlAsync(
            canvasModel,
            workspaceDir,
            layouts,
            activeCompId,
            activeQuestionSpecId,
            query.AppTheme,
            assetUrlResolver,
            cancellationToken);
        return Result<GetDraftCanvasHtmlResult>.Success(
            new GetDraftCanvasHtmlResult(html, activeCompId, activeQuestionSpecId));
    }

    private static CanvasDraftModel ToCanvasDraftModel(
        WorkspaceDraft draft,
        IReadOnlyList<BlueprintComponent> activeComponents) =>
        new(
            draft.WorkingDirectory,
            activeComponents.Select(c => new CanvasComponentModel(
                c.Id,
                c.Kind == BlueprintComponentKind.Quiz,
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
                                BlueprintContentMode.Data => CanvasContentMode.Data,
                                BlueprintContentMode.BodyFile => CanvasContentMode.BodyFile,
                                _ => CanvasContentMode.None
                            },
                            Data: s.Content.Data,
                            BodyFile: s.Content.BodyFile))).ToList())).ToList());
}
