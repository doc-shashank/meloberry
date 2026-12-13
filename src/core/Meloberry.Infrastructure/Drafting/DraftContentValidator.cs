using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.ContentSpecs;

namespace Meloberry.Infrastructure.Drafting;

public sealed class DraftContentValidator(
    ISessionIrLoader sessionIrLoader,
    IContentInspector contentInspector,
    LintHandler? lintHandler = null) : IDraftContentValidator
{
    public async Task<IReadOnlyList<DraftSpecValidationIssue>> ValidateDraftAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(workspaceDirectory))
            return [];

        var fullWs = Path.GetFullPath(workspaceDirectory);
        var issues = new List<DraftSpecValidationIssue>();
        var lintComponents = new List<SessionComponent>();
        var targetLookup = new Dictionary<string, (string CompId, string SpecId)>(StringComparer.OrdinalIgnoreCase);
        var compFallbackSpec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int compIdx = 0;
        foreach (var comp in draft.ResolveActiveComponents())
        {
            compIdx++;
            var items = comp.OrderedItems ?? [];

            var articleBlocks = new List<ArticleBlock>();
            var linkCards = new List<ArticleLinkCard>();
            var quizQuestions = new List<Question>();
            bool hasAnyFilledSpec = false;

            foreach (var spec in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!WorkspaceDraft.IsSpecFilled(spec))
                    continue;

                hasAnyFilledSpec = true;
                compFallbackSpec.TryAdd(comp.Id, spec.Id);
                var content = spec.Content!;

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

                var structuralIssue = ValidateParsedSpec(comp.Id, spec, parseRes.Value, draft.AllowPlaceholdersOnFinalize);
                if (structuralIssue is not null)
                {
                    issues.Add(structuralIssue);
                    continue;
                }

                var matIssues = new List<SpecMaterializationIssue>();
                await DraftSpecMaterializer.CollectInMemoryEntitiesAsync(
                    comp.Id,
                    spec.Id,
                    parseRes.Value,
                    fullWs,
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
                session, fullWs, cancellationToken, allowPlaceholderImages: draft.AllowPlaceholdersOnFinalize);

            var existingKeys = new HashSet<(string, string, string)>(
                issues.Select(x => (x.ComponentId, x.SpecId, x.ErrorCode)));

            foreach (var lintIssue in lintReport.Issues)
            {
                if (!string.Equals(lintIssue.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                    continue;

                var (cId, sId) = MapLintTarget(lintIssue.TargetId, targetLookup, compFallbackSpec);
                if (existingKeys.Add((cId, sId, lintIssue.Code)))
                    issues.Add(new DraftSpecValidationIssue(cId, sId, lintIssue.Code, lintIssue.Message));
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
        CollectImagePaths(obj, paths);
        foreach (var rawPath in paths)
        {
            var norm = PathConfinement.NormalizeRelativeAssetPath(rawPath) ?? string.Empty;
            if (allowPlaceholders && PathConfinement.IsPlaceholderAssetPath(norm))
                continue;

            if (!PathConfinement.TryResolveInside(fullWs, rawPath, out var fullImg) || !File.Exists(fullImg))
            {
                return new DraftSpecValidationIssue(
                    compId, specId,
                    "Draft.ImageNotFound",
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

    private static void CollectImagePaths(JsonElement el, List<string> paths)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (p.Name == "imagePath" && p.Value.ValueKind == JsonValueKind.String)
                {
                    var val = p.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(val)) paths.Add(val);
                }
                else if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    CollectImagePaths(p.Value, paths);
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                CollectImagePaths(item, paths);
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

    private static DraftSpecValidationIssue? ValidateParsedSpec(
        string compId,
        BlueprintSpecInstance spec,
        DeclarativeApplySpec parsed,
        bool allowPlaceholders)
    {
        var questions = parsed.Questions;
        var blocks = parsed.Blocks;

        if (questions is { Count: > 0 })
        {
            var q = questions[0];
            var qType = (q.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (qType == "mcq")
            {
                if (string.IsNullOrWhiteSpace(q.Text) && string.IsNullOrWhiteSpace(q.ImagePath))
                    return new(compId, spec.Id, "Lint.McqEmptyPrompt", "MCQ must have a non-empty stem or image.");
                if (q.Options.Count < 2 || q.Options.Count > 26)
                    return new(compId, spec.Id, "Lint.McqOptionCount", $"MCQ must have 2..26 options (found {q.Options.Count}).");
                if (!q.Options.Any(o => o.IsCorrect))
                    return new(compId, spec.Id, "Lint.McqNoCorrectOption", "MCQ must mark at least one option as isCorrect: true.");
            }
            else if (qType == "flashcard")
            {
                bool hasFront = q.Front is not null && (!string.IsNullOrWhiteSpace(q.Front.Text) || !string.IsNullOrWhiteSpace(q.Front.ImagePath));
                bool hasBack = q.Back is not null && (!string.IsNullOrWhiteSpace(q.Back.Text) || !string.IsNullOrWhiteSpace(q.Back.ImagePath));
                if (!hasFront || !hasBack)
                    return new(compId, spec.Id, "Lint.FlashcardEmptySide", "Flashcard must have non-empty front and back content.");
            }
            else if (qType == "spot-error" && !string.IsNullOrWhiteSpace(q.PayloadJson))
            {
                if (PayloadCodec.TryDeserialize<SpotErrorPayload>(q.PayloadJson, out var spot) && spot is not null)
                {
                    int candidateCount = spot.Segments.Count(s => s.IsCandidate);
                    if (candidateCount < 2)
                        return new(compId, spec.Id, "Lint.SpotErrorSpans", "spot-error requires at least 2 [span] tokens.");
                }
            }
            else if (qType == "relabel" && !allowPlaceholders)
            {
                string? relabelImg = q.ImagePath;
                if (string.IsNullOrWhiteSpace(relabelImg) &&
                    PayloadCodec.TryDeserialize<RelabelImagePayload>(q.PayloadJson, out var rel))
                {
                    relabelImg = rel?.ImagePath;
                }
                if (string.IsNullOrWhiteSpace(relabelImg))
                    return new(compId, spec.Id, "Lint.RelabelMissingImage", "relabel requires a workspace-relative image.");
            }
        }
        else if (blocks is { Count: > 0 })
        {
            var b = blocks[0];
            var bKind = (b.Kind ?? string.Empty).Trim().ToLowerInvariant();
            if (bKind == "text" && string.IsNullOrWhiteSpace(b.Text))
                return new(compId, spec.Id, "Lint.EmptyTextBlock", "Text block cannot be empty.");
            if (bKind == "image" && string.IsNullOrWhiteSpace(b.ImagePath))
                return new(compId, spec.Id, "Lint.MissingImagePath", "Image block requires a valid image path.");
            if (bKind == "diagram-explore" && !allowPlaceholders)
            {
                string? diagImg = b.ImagePath;
                if (string.IsNullOrWhiteSpace(diagImg) &&
                    PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var diag))
                {
                    diagImg = diag?.ImagePath;
                }
                if (string.IsNullOrWhiteSpace(diagImg))
                    return new(compId, spec.Id, "Lint.DiagramExploreMissingImage", "diagram-explore requires a workspace-relative image.");
            }
        }

        return null;
    }
}
