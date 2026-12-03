using Meloberry.Application.Abstractions;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Payloads;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Infrastructure.Services;

public sealed class DraftContentValidator(
    IDeclarativeSpecLoader specLoader,
    IContentInspector contentInspector) : IDraftContentValidator
{
    private static readonly HashSet<string> PlaceholderAssets = new(StringComparer.OrdinalIgnoreCase)
        { "assets/placeholder.png", "assets/fig1.png", "assets/figure.png" };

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

        foreach (var comp in draft.ResolveActiveComponents())
        {
            var items = comp.OrderedItems is { Count: > 0 }
                ? comp.OrderedItems
                : SpecOrderExpander.Expand(comp);

            foreach (var spec in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsFilled(spec))
                    continue;

                var content = spec.Content!;
                string rawBody = string.Empty;
                if (content.Mode == BlueprintContentMode.MarkdownFile)
                {
                    if (!PathConfinement.TryResolveInside(fullWs, content.MarkdownFilePath, out var fullFile) || !File.Exists(fullFile))
                    {
                        issues.Add(new DraftSpecValidationIssue(
                            comp.Id, spec.Id,
                            "Draft.FileNotFound",
                            $"Referenced Markdown file '{content.MarkdownFilePath}' was not found.",
                            "Ensure the file exists inside the workspace."));
                        continue;
                    }
                    rawBody = await File.ReadAllTextAsync(fullFile, cancellationToken);
                }
                else if (content.Mode is BlueprintContentMode.RawText or BlueprintContentMode.ImageFile)
                {
                    rawBody = content.RawText ?? string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(content.ImagePath))
                {
                    var normalizedImg = content.ImagePath.Trim().Replace('\\', '/');
                    while (normalizedImg.StartsWith("./", StringComparison.Ordinal))
                        normalizedImg = normalizedImg[2..];
                    bool isAllowedPlaceholder = draft.AllowPlaceholdersOnFinalize && PlaceholderAssets.Contains(normalizedImg);

                    if (!isAllowedPlaceholder)
                    {
                        if (!PathConfinement.TryResolveInside(fullWs, content.ImagePath, out var fullImg) || !File.Exists(fullImg))
                        {
                            issues.Add(new DraftSpecValidationIssue(
                                comp.Id, spec.Id,
                                "Draft.ImageNotFound",
                                $"Referenced image '{content.ImagePath}' was not found.",
                                "Verify the image path is workspace-relative and exists on disk."));
                            continue;
                        }

                        var verifyImg = await contentInspector.VerifyStoredAssetAsync(fullWs, content.ImagePath, cancellationToken);
                        if (!verifyImg.IsSuccess)
                        {
                            issues.Add(new DraftSpecValidationIssue(
                                comp.Id, spec.Id,
                                verifyImg.Error!.Code,
                                verifyImg.Error!.Description,
                                verifyImg.Error!.Hint));
                            continue;
                        }
                    }
                }

                var parseRes = await specLoader.ParseFragmentAsync(
                    spec.Topic,
                    rawBody,
                    spec.Subtype,
                    content.ImagePath,
                    content.Caption,
                    content.AltText,
                    cancellationToken);

                if (!parseRes.IsSuccess)
                {
                    issues.Add(new DraftSpecValidationIssue(
                        comp.Id, spec.Id,
                        parseRes.Error!.Code,
                        parseRes.Error!.Description,
                        parseRes.Error!.Hint));
                    continue;
                }

                var structuralIssue = ValidateParsedSpec(comp.Id, spec, parseRes.Value, draft.AllowPlaceholdersOnFinalize);
                if (structuralIssue is not null)
                {
                    issues.Add(structuralIssue);
                    continue;
                }

                var wrapped = MarkdownSmartWrapper.SmartWrapSingleFragment(
                    spec.Topic, spec.Subtype, rawBody, content.ImagePath, content.Caption, content.AltText, out _);
                var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                MarkdownSmartWrapper.CollectReferencedAssets(wrapped, assets);
                foreach (var relAsset in assets)
                {
                    if (PlaceholderAssets.Contains(relAsset) && draft.AllowPlaceholdersOnFinalize)
                        continue;

                    if (!PathConfinement.TryResolveInside(fullWs, relAsset, out var assetFull) || !File.Exists(assetFull))
                    {
                        issues.Add(new DraftSpecValidationIssue(
                            comp.Id, spec.Id,
                            "Draft.AssetNotFound",
                            $"Referenced asset '{relAsset}' does not exist in workspace.",
                            "Extract or copy the asset into ./assets/ before finalizing."));
                        break;
                    }
                }
            }
        }

        return issues;
    }

    private static bool IsFilled(BlueprintSpecInstance spec)
    {
        if (spec.Content is null || spec.Content.Mode == BlueprintContentMode.None)
            return false;

        return spec.Content.Mode switch
        {
            BlueprintContentMode.RawText => !string.IsNullOrWhiteSpace(spec.Content.RawText),
            BlueprintContentMode.MarkdownFile => !string.IsNullOrWhiteSpace(spec.Content.MarkdownFilePath),
            BlueprintContentMode.ImageFile => !string.IsNullOrWhiteSpace(spec.Content.ImagePath),
            _ => false
        };
    }

    private static DraftSpecValidationIssue? ValidateParsedSpec(
        string compId,
        BlueprintSpecInstance spec,
        DeclarativeApplySpec parsed,
        bool allowPlaceholders)
    {
        var blocks = parsed.Blocks ?? parsed.Components?.FirstOrDefault()?.Blocks;
        var questions = parsed.Questions ?? parsed.Components?.FirstOrDefault()?.Questions;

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
                    return new(compId, spec.Id, "Lint.McqNoCorrectOption", "MCQ must mark at least one option with '- [x]'.");
            }
            else if (qType == "flashcard")
            {
                bool hasFront = q.Front is not null && (!string.IsNullOrWhiteSpace(q.Front.Text) || !string.IsNullOrWhiteSpace(q.Front.ImagePath));
                bool hasBack = q.Back is not null && (!string.IsNullOrWhiteSpace(q.Back.Text) || !string.IsNullOrWhiteSpace(q.Back.ImagePath));
                if (!hasFront || !hasBack)
                    return new(compId, spec.Id, "Lint.FlashcardEmptySide", "Flashcard must have non-empty :::front and :::back content.");
            }
            else if (qType == "spot-error" && !string.IsNullOrWhiteSpace(q.PayloadJson))
            {
                if (Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(q.PayloadJson, out var spot) && spot is not null)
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
                    Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(q.PayloadJson, out var rel))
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
                    Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var diag))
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
