using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Drafting;

public sealed class DraftContentValidator(
    ISessionIrLoader sessionIrLoader,
    IContentInspector contentInspector,
    ISidecarFileReader sidecarFileReader,
    LintHandler? lintHandler = null) : IDraftContentValidator
{
    public async Task<IReadOnlyList<DraftSpecValidationIssue>> ValidateDraftAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        CancellationToken cancellationToken = default,
        bool checkEmptyStructure = false)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(workspaceDirectory))
            return [];

        var fullWs = Path.GetFullPath(workspaceDirectory);
        var issues = new List<DraftSpecValidationIssue>();
        if (checkEmptyStructure)
            CollectEmptyStructureIssues(draft, issues);
        var lintComponents = new List<SessionComponent>();
        var targetLookup = new Dictionary<string, (string CompId, string SpecId)>(StringComparer.OrdinalIgnoreCase);
        var compFallbackSpec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var usedSessionRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int compIdx = 0;
        foreach (var comp in draft.Components)
        {
            compIdx++;
            if (!string.IsNullOrWhiteSpace(comp.Id) && !usedSessionRefs.Add(comp.Id))
            {
                issues.Add(new DraftSpecValidationIssue(
                    comp.Id, comp.Id,
                    "Address.DuplicateRef",
                    $"Duplicate ref '{comp.Id}' across session.",
                    "Ensure every component and spec uses a unique ID across the session."));
            }

            var items = comp.OrderedItems ?? [];

            var articleBlocks = new List<ArticleBlock>();
            var linkCards = new List<ArticleLinkCard>();
            var quizQuestions = new List<Question>();
            bool hasAnyFilledSpec = false;

            foreach (var spec in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(spec.Id) &&
                    !string.Equals(spec.Topic, "link", StringComparison.OrdinalIgnoreCase) &&
                    !usedSessionRefs.Add(spec.Id))
                {
                    issues.Add(new DraftSpecValidationIssue(
                        comp.Id, spec.Id,
                        "Address.DuplicateRef",
                        $"Duplicate ref '{spec.Id}' across session (component '{comp.Id}'). Spec IDs must be unique across all components.",
                        "Assign a unique 'id' to each block/question or use component-prefixed IDs."));
                }

                var content = spec.Content;
                if (content is null || content.Mode == BlueprintContentMode.None)
                    continue;

                if (content.Mode == BlueprintContentMode.Data && content.Data is not { ValueKind: JsonValueKind.Object })
                {
                    issues.Add(new DraftSpecValidationIssue(
                        comp.Id, spec.Id,
                        "Json.InvalidPayload",
                        "Content mode 'data' requires a JSON object in 'data'."));
                    continue;
                }

                hasAnyFilledSpec = true;
                compFallbackSpec.TryAdd(comp.Id, spec.Id);

                var parseRes = await sessionIrLoader.ParseSpecDataAsync(
                    spec.Topic,
                    content.Data,
                    content.Mode == BlueprintContentMode.BodyFile ? content.BodyFile : null,
                    fullWs,
                    spec.Id,
                    cancellationToken: cancellationToken);

                if (!parseRes.IsSuccess)
                {
                    issues.Add(new DraftSpecValidationIssue(
                        comp.Id, spec.Id,
                        parseRes.Error!.Code,
                        parseRes.Error!.Description,
                        parseRes.Error!.Hint));
                    continue;
                }

                var assetErr = await VerifySpecImagesAsync(content.Data, fullWs, draft.AllowPlaceholdersOnFinalize, comp.Id, spec.Id, cancellationToken);
                if (assetErr is not null)
                {
                    issues.Add(assetErr);
                    continue;
                }

                var matIssues = new List<SpecMaterializationIssue>();
                await SpecMaterializer.CollectInMemoryEntitiesAsync(
                    comp.Id,
                    spec.Id,
                    parseRes.Value,
                    fullWs,
                    sidecarFileReader,
                    articleBlocks,
                    linkCards,
                    quizQuestions,
                    targetLookup,
                    matIssues,
                    cancellationToken);

                foreach (var mi in matIssues)
                    issues.Add(new DraftSpecValidationIssue(mi.ComponentId, mi.SpecId, mi.ErrorCode, mi.Message, mi.Hint));
            }

            if (!hasAnyFilledSpec)
                continue;

            if (comp.Kind == BlueprintComponentKind.Article)
            {
                lintComponents.Add(SessionComponent.Rehydrate(
                    comp.Id, "Session_DraftPreview", compIdx, ComponentKind.Article,
                    quiz: null, articleBlocks: articleBlocks, layoutOverrides: null,
                    title: comp.Title, refKey: comp.Id, linkCards: linkCards));
            }
            else if (comp.Kind == BlueprintComponentKind.CaseStudy)
            {
                var quiz = Quiz.Rehydrate(comp.Id, QuizType.Mixed, fullWs, quizQuestions, name: comp.Title);
                lintComponents.Add(SessionComponent.Rehydrate(
                    comp.Id, "Session_DraftPreview", compIdx, ComponentKind.CaseStudy,
                    quiz: quiz, articleBlocks: articleBlocks, layoutOverrides: null,
                    title: comp.Title, refKey: comp.Id, linkCards: linkCards));
            }
            else
            {
                var quiz = Quiz.Rehydrate(comp.Id, QuizType.Mixed, fullWs, quizQuestions, name: comp.Title);
                lintComponents.Add(SessionComponent.Rehydrate(
                    comp.Id, "Session_DraftPreview", compIdx, ComponentKind.Quiz,
                    quiz: quiz, articleBlocks: [], layoutOverrides: null,
                    title: comp.Title, refKey: comp.Id));
            }
        }

        if (lintHandler is not null && lintComponents.Count > 0)
        {
            var session = StudySession.Rehydrate(
                "Session_DraftPreview", fullWs, activeComponentId: null, components: lintComponents,
                name: draft.Title, description: draft.Description);
            var lintReport = await lintHandler.LintSessionInMemoryAsync(
                session, fullWs, cancellationToken, checkAssetDirectory: false, allowPlaceholderImages: draft.AllowPlaceholdersOnFinalize);

            var existingKeys = new HashSet<(string, string, string)>(
                issues.Select(x => (x.ComponentId, x.SpecId, x.ErrorCode)));

            foreach (var lintIssue in lintReport.Issues)
            {
                var severity = string.Equals(lintIssue.Severity, "Warning", StringComparison.OrdinalIgnoreCase)
                    ? "Warning"
                    : "Error";
                var (cId, sId) = MapLintTarget(lintIssue.TargetId, targetLookup, compFallbackSpec);
                if (existingKeys.Add((cId, sId, lintIssue.Code)))
                    issues.Add(new DraftSpecValidationIssue(cId, sId, lintIssue.Code, lintIssue.Message, Severity: severity));
            }
        }

        return issues;
    }

    private async Task<DraftSpecValidationIssue?> VerifySpecImagesAsync(
        JsonElement? data,
        string fullWs,
        bool allowPlaceholders,
        string compId,
        string specId,
        CancellationToken ct)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj)
            return null;

        var paths = new List<string>();
        MarkdownAssetReferenceExtractor.ExtractRawImageFieldValuesFromJsonElement(obj, paths);
        foreach (var rawPath in paths)
        {
            var norm = PathConfinement.NormalizeRelativeAssetPath(rawPath) ?? string.Empty;
            if (allowPlaceholders && PathConfinement.IsPlaceholderAssetPath(norm))
                continue;

            if (!PathConfinement.TryResolveInside(fullWs, rawPath, out var fullImg))
            {
                return new DraftSpecValidationIssue(
                    compId, specId,
                    "Asset.InvalidPath",
                    $"Referenced image path '{rawPath}' must be relative and stay inside the active workspace.",
                    "Use a workspace-relative path under assets/ without '..' traversal.");
            }

            if (!File.Exists(fullImg))
            {
                return new DraftSpecValidationIssue(
                    compId, specId,
                    "Asset.NotFound",
                    $"Referenced image '{rawPath}' was not found.",
                    "Verify the image path is workspace-relative and exists on disk.");
            }

            var verifyImg = await contentInspector.VerifyStoredAssetAsync(fullWs, rawPath, ct);
            if (!verifyImg.IsSuccess)
            {
                return new DraftSpecValidationIssue(
                    compId, specId,
                    verifyImg.Error!.Code,
                    verifyImg.Error!.Description,
                    verifyImg.Error!.Hint);
            }
        }

        return null;
    }

    private static void CollectEmptyStructureIssues(WorkspaceDraft draft, List<DraftSpecValidationIssue> issues)
    {
        if (draft.Components.Count == 0)
        {
            issues.Add(new DraftSpecValidationIssue(
                "$",
                "components",
                "Lint.EmptySession",
                "Session must contain at least one component.",
                "Add at least one article or quiz component to 'components[]'."));
            return;
        }

        foreach (var comp in draft.Components)
        {
            if (comp.OrderedItems is null || comp.OrderedItems.Count == 0)
            {
                var expectedField = comp.Kind == BlueprintComponentKind.Article ? "blocks[]" : "questions[]";
                issues.Add(new DraftSpecValidationIssue(
                    comp.Id,
                    comp.Id,
                    "Lint.EmptyComponent",
                    $"Component '{comp.Id}' has no items. Provide at least one entry in '{expectedField}'.",
                    $"Populate '{expectedField}' for component '{comp.Id}' or remove the empty component."));
            }
        }
    }

    private static (string CompId, string SpecId) MapLintTarget(
        string targetId,
        Dictionary<string, (string CompId, string SpecId)> targetLookup,
        Dictionary<string, string> compFallbackSpec)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return ("draft", "session");

        if (targetLookup.TryGetValue(targetId, out var direct))
            return direct;

        var colonIdx = targetId.IndexOf(':');
        if (colonIdx > 0)
        {
            var baseTarget = targetId[..colonIdx];
            if (targetLookup.TryGetValue(baseTarget, out var prefixMatch))
                return prefixMatch;
            if (compFallbackSpec.TryGetValue(baseTarget, out var compSpec))
                return (baseTarget, compSpec);
        }

        if (compFallbackSpec.TryGetValue(targetId, out var fallback))
            return (targetId, fallback);

        return (targetId, targetId);
    }
}
