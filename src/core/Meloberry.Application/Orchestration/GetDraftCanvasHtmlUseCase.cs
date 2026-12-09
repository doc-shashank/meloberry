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

        var draft = await draftRepository.LoadOrCreateDefaultAsync(workspaceDir, cancellationToken);
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);

        var activeComponents = draft.ResolveActiveComponents();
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
                                BlueprintContentMode.RawText => CanvasContentMode.RawText,
                                BlueprintContentMode.MarkdownFile => CanvasContentMode.MarkdownFile,
                                BlueprintContentMode.ImageFile => CanvasContentMode.ImageFile,
                                _ => CanvasContentMode.None
                            },
                            RawText: s.Content.RawText,
                            MarkdownFilePath: s.Content.MarkdownFilePath,
                            ImagePath: s.Content.ImagePath,
                            Caption: s.Content.Caption,
                            AltText: s.Content.AltText))).ToList())).ToList());
}
