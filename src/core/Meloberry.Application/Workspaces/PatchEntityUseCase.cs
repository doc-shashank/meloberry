using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Application.Workspaces.JsonNodeReaders;

namespace Meloberry.Application.Workspaces;

public sealed record PatchEntityCommand(
    string Address,
    string? JsonFilePath = null,
    string? InlineJson = null,
    IReadOnlyList<string>? SetPairs = null,
    string? MoveSpec = null,
    string? AssetBaseDirectoryOverride = null,
    string? MoveToTargetAddress = null,
    int? MoveToIndex = null,
    IReadOnlyList<string>? ExactOrderIds = null,
    bool IsMarkdown = false,
    string? MarkdownSubtype = null,
    string? AttachedImagePath = null);

public sealed record PatchEntityResponse(
    string TargetId,
    string EntityKind,
    string WorkspaceId,
    int? NewIndex = null,
    IReadOnlyList<string>? UpdatedFields = null);

public sealed class PatchEntityHandler(
    EntityAddressResolver addressResolver,
    IWorkspaceRepository repository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IContentInspector contentInspector,
    IDeclarativeSpecLoader specLoader,
    IContentSpecRegistry? specRegistry = null)
{
    private readonly IContentSpecRegistry _specRegistry = specRegistry ?? ContentSpecRegistry.Default;

    private static readonly Dictionary<string, HashSet<string>> AllowedKeysByKind = new(StringComparer.Ordinal)
    {
        ["session"] = new(StringComparer.OrdinalIgnoreCase) { "name", "description" },
        ["quiz"] = new(StringComparer.OrdinalIgnoreCase) { "name", "description" },
        ["component"] = new(StringComparer.OrdinalIgnoreCase) { "title", "ref", "layoutOverrides", "links" }
    };

    private IContentSpecModule? ResolveSpecModule(ResolvedEntity target)
    {
        if (target.EntityKind == "articleBlock" && target.ArticleBlock is not null &&
            _specRegistry.TryGetByBlockKind(target.ArticleBlock.Kind, out var blockMod))
        {
            return blockMod;
        }
        if (target.EntityKind == "question" && target.Question is not null &&
            _specRegistry.TryGetByQuestionType(target.Question.Type, out var qMod))
        {
            return qMod;
        }
        return null;
    }

    private SpecPatchContext CreatePatchContext(string storageDir, string jsonDir) =>
        new(
            (imgNode, path, allowNull, invalidMsg, treatWhitespaceAsNull, ct) =>
                TryCopyPatchedImageAsync(imgNode, path, allowNull, invalidMsg, storageDir, jsonDir, ct, treatWhitespaceAsNull),
            (rawImgPath, ct) =>
                JsonQuestionMaterializer.CopyConfinedImageAsync(
                    rawImgPath, jsonDir, storageDir, contentInspector, ct,
                    workspaceCwdDirectory: workingDirectoryProvider.GetCurrentDirectory()),
            async (parentQuestionId, containerId, stem, qArr, ct) =>
            {
                var wrapperJson = new JsonObject
                {
                    ["kind"] = "quiz",
                    ["quizType"] = "mixed",
                    ["questions"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "case",
                            ["stem"] = string.IsNullOrWhiteSpace(stem) ? "Case stem" : stem,
                            ["questions"] = qArr.DeepClone()
                        }
                    }
                }.ToJsonString();

                var parsedSpecRes = await specLoader.LoadFromTextAsync(wrapperJson, ct);
                if (!parsedSpecRes.IsSuccess)
                    return NormalizeCaseSubQuestionError(parsedSpecRes.Error!);

                var subSpecs = parsedSpecRes.Value.Questions?.FirstOrDefault()?.SubQuestions;
                if (subSpecs is null || subSpecs.Count < 2)
                    return new Error("Patch.InvalidValue", "'questions' must contain at least 2 valid sub-questions.", ErrorType.Validation, Path: "questions");

                return await JsonQuestionMaterializer.MaterializeCaseSubQuestionsAsync(
                    parentQuestionId,
                    containerId,
                    subSpecs,
                    jsonDir,
                    storageDir,
                    contentInspector,
                    ct,
                    workspaceCwdDirectory: workingDirectoryProvider.GetCurrentDirectory());
            });

    public async Task<Result<PatchEntityResponse>> HandleAsync(PatchEntityCommand command, CancellationToken cancellationToken = default)
    {
        bool hasReorgOp = !string.IsNullOrWhiteSpace(command.MoveSpec) ||
                          !string.IsNullOrWhiteSpace(command.MoveToTargetAddress) ||
                          (command.ExactOrderIds is { Count: > 0 });

        if (command.MoveToIndex.HasValue && string.IsNullOrWhiteSpace(command.MoveToTargetAddress))
            return new Error("Cli.InvalidArgs", "Option '--at' requires '--to <compAddr>'.", ErrorType.Validation);

        if (!string.IsNullOrWhiteSpace(command.MoveToTargetAddress) && !string.IsNullOrWhiteSpace(command.MoveSpec))
            return new Error("Cli.InvalidArgs", "Options '--to' and '--move' cannot be combined.", ErrorType.Validation);

        if (command.IsMarkdown &&
            ((command.SetPairs is { Count: > 0 }) || hasReorgOp || command.MoveToIndex.HasValue))
        {
            return new Error("Cli.InvalidArgs", "Option '--md' cannot be combined with '--set', '--move', '--to', '--at', or '--order'.", ErrorType.Validation);
        }

        if (!command.IsMarkdown &&
            (!string.IsNullOrWhiteSpace(command.MarkdownSubtype) || !string.IsNullOrWhiteSpace(command.AttachedImagePath)))
        {
            return new Error("Cli.InvalidArgs", "Options '--subtype' and '--image' require '--md'.", ErrorType.Validation);
        }

        if (command.IsMarkdown)
            return await HandleMarkdownPatchAsync(command, cancellationToken);

        if (string.IsNullOrWhiteSpace(command.JsonFilePath) &&
            command.InlineJson is null &&
            (command.SetPairs is null || command.SetPairs.Count == 0) &&
            !hasReorgOp)
        {
            return new Error("Patch.Empty", "Provide a patch JSON file/'-', --set k=v, --move <idx>:<shift|exchange>, --to <targetComp>, or --order <ids>.", ErrorType.Validation);
        }

        var resolved = await addressResolver.ResolveAsync(command.Address, cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;
        var target = resolved.Value;

        JsonObject patchObj = [];
        bool hasBaseOverride = !string.IsNullOrWhiteSpace(command.AssetBaseDirectoryOverride);
        string jsonDir = hasBaseOverride
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.AssetBaseDirectoryOverride)
            : workingDirectoryProvider.GetCurrentDirectory();

        if (!string.IsNullOrWhiteSpace(command.JsonFilePath) || command.InlineJson is not null)
        {
            string rawJson;
            if (command.InlineJson is not null)
            {
                rawJson = command.InlineJson.TrimStart('\uFEFF');
            }
            else
            {
                if (!File.Exists(command.JsonFilePath))
                    return new Error("Json.FileNotFound", $"JSON file '{command.JsonFilePath}' was not found.", ErrorType.NotFound);
                rawJson = (await File.ReadAllTextAsync(command.JsonFilePath, cancellationToken)).TrimStart('\uFEFF');
                if (!hasBaseOverride)
                    jsonDir = Path.GetDirectoryName(Path.GetFullPath(command.JsonFilePath)) ?? jsonDir;
            }

            if (string.IsNullOrWhiteSpace(rawJson))
                return new Error("Json.InvalidSpec", "Patch JSON input cannot be empty.", ErrorType.Validation);

            try
            {
                var node = JsonNode.Parse(rawJson, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                if (node is not JsonObject obj)
                    return new Error("Json.InvalidSpec", "Patch JSON must be a JSON object.", ErrorType.Validation);
                patchObj = obj;
            }
            catch (JsonException ex)
            {
                return new Error("Json.ParseError", $"Invalid patch JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
            }
        }

        var schemaKey = GetSchemaKey(target);
        var specModule = ResolveSpecModule(target);

        if (command.SetPairs is not null)
        {
            foreach (var pair in command.SetPairs)
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0)
                    return new Error("Patch.InvalidSet", $"Invalid --set '{pair}'. Expected key=value.", ErrorType.Validation);

                var keyPath = pair[..eq].Trim();
                var rawVal = pair[(eq + 1)..];
                var setRes = ApplySetPair(patchObj, specModule, keyPath, rawVal);
                if (!setRes.IsSuccess) return setRes.Error!;
            }
        }

        if (patchObj.Count == 0 && !hasReorgOp)
            return new Error("Patch.Empty", "Patch payload contains no fields to update. Provide at least one field, --set k=v, --move, --to, or --order.", ErrorType.Validation);

        var allowedKeys = specModule?.AllowedPatchFields
            ?? (AllowedKeysByKind.TryGetValue(schemaKey, out var staticAllowed) ? staticAllowed : null);
        if (allowedKeys is not null)
        {
            foreach (var kv in patchObj)
            {
                if (!allowedKeys.Contains(kv.Key))
                {
                    var hint = TextSimilarity.FindClosest(kv.Key, allowedKeys);
                    return new Error(
                        "Patch.UnknownField",
                        $"Unknown or unsupported field '{kv.Key}' for {schemaKey}.",
                        ErrorType.Validation,
                        Path: kv.Key,
                        Hint: hint is null ? null : $"Did you mean '{hint}'?");
                }
            }
        }

        var updatedFields = patchObj.Select(kv => kv.Key).ToList();
        var existingAssets = WorkspaceApplyHandler.CaptureExistingAssets(target.StorageDirectory);
        bool persisted = false;

        try
        {
            var mutateRes = target.EntityKind switch
            {
                "session" => ApplySessionPatch(target.Session!, patchObj),
                "quiz" => ApplyQuizPatch(target.Quiz!, patchObj),
                "component" => await ApplyComponentPatchAsync(target.Session!, target.Component!, target.StorageDirectory, jsonDir, patchObj, cancellationToken),
                "articleBlock" => await ApplyBlockPatchAsync(target.Session!, target.ArticleBlock!, target.StorageDirectory, jsonDir, patchObj, cancellationToken),
                "question" => await ApplyQuestionPatchAsync(target, jsonDir, patchObj, cancellationToken),
                _ => new Error("Patch.UnsupportedTarget", $"Cannot patch '{target.EntityKind}'.", ErrorType.Validation)
            };

            if (!mutateRes.IsSuccess) return mutateRes.Error!;

            int? newIndex = null;
            if (!string.IsNullOrWhiteSpace(command.MoveToTargetAddress))
            {
                var toRes = await ApplyMoveToAsync(target, command.MoveToTargetAddress, command.MoveToIndex, cancellationToken);
                if (!toRes.IsSuccess) return toRes.Error!;
                newIndex = toRes.Value;
                updatedFields.Add("component");
                updatedFields.Add("index");
            }
            else if (!string.IsNullOrWhiteSpace(command.MoveSpec))
            {
                var moveRes = ApplyMove(target, command.MoveSpec);
                if (!moveRes.IsSuccess) return moveRes.Error!;
                newIndex = moveRes.Value;
                updatedFields.Add("index");
            }

            if (command.ExactOrderIds is { Count: > 0 })
            {
                var orderRes = ApplyExactOrder(target, command.ExactOrderIds);
                if (!orderRes.IsSuccess) return orderRes.Error!;
                updatedFields.Add("order");
            }

            if (target.Session is not null && !hasReorgOp)
            {
                switch (target.EntityKind)
                {
                    case "session":
                        await repository.UpdateSessionMetadataAsync(target.Session, cancellationToken);
                        break;
                    case "component":
                        await repository.UpdateComponentAsync(target.Session, target.Component!, cancellationToken);
                        break;
                    case "articleBlock":
                        await repository.UpdateArticleBlockAsync(target.Session, target.ArticleBlock!, cancellationToken);
                        break;
                    case "question":
                        await repository.UpdateQuestionAsync(
                            new QuizOwnerContext(target.Session, target.Component, target.Quiz!, target.StorageDirectory),
                            target.Question!,
                            cancellationToken);
                        break;
                    default:
                        await repository.SaveSessionAsync(target.Session, cancellationToken);
                        break;
                }
            }
            else if (target.Quiz is not null && !hasReorgOp)
            {
                switch (target.EntityKind)
                {
                    case "quiz":
                        await repository.UpdateQuizMetadataAsync(target.Quiz, cancellationToken);
                        break;
                    case "question":
                        await repository.UpdateQuestionAsync(
                            new QuizOwnerContext(null, null, target.Quiz, target.StorageDirectory),
                            target.Question!,
                            cancellationToken);
                        break;
                    default:
                        await repository.SaveQuizAsync(target.Quiz, cancellationToken);
                        break;
                }
            }
            else if (target.Session is not null)
            {
                await repository.SaveSessionAsync(target.Session, cancellationToken);
            }
            else if (target.Quiz is not null)
            {
                await repository.SaveQuizAsync(target.Quiz, cancellationToken);
            }

            persisted = true;
            return new PatchEntityResponse(
                target.EntityId,
                target.EntityKind,
                target.WorkspaceId,
                newIndex,
                updatedFields.Count > 0 ? updatedFields : null);
        }
        finally
        {
            if (!persisted)
                WorkspaceApplyHandler.CleanupNewlyAddedAssets(target.StorageDirectory, existingAssets);
        }
    }

    private async Task<Result<PatchEntityResponse>> HandleMarkdownPatchAsync(
        PatchEntityCommand command,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.JsonFilePath) &&
            command.InlineJson is null &&
            string.IsNullOrWhiteSpace(command.AttachedImagePath))
        {
            return new Error("Patch.Empty", "Provide a Markdown file/'-' or --image when using --md.", ErrorType.Validation);
        }

        var resolved = await addressResolver.ResolveAsync(command.Address, ct);
        if (!resolved.IsSuccess) return resolved.Error!;
        var target = resolved.Value;

        if (target.EntityKind is not ("articleBlock" or "question"))
        {
            return new Error(
                "Patch.UnsupportedMarkdownTarget",
                $"Option '--md' only supports articleBlock or question targets (got '{target.EntityKind}').",
                ErrorType.Validation);
        }

        bool hasBaseOverride = !string.IsNullOrWhiteSpace(command.AssetBaseDirectoryOverride);
        string baseDir = hasBaseOverride
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.AssetBaseDirectoryOverride)
            : workingDirectoryProvider.GetCurrentDirectory();

        string rawFragment = string.Empty;
        if (command.InlineJson is not null)
        {
            rawFragment = command.InlineJson.TrimStart('\uFEFF');
        }
        else if (!string.IsNullOrWhiteSpace(command.JsonFilePath))
        {
            if (!File.Exists(command.JsonFilePath))
                return new Error("Json.FileNotFound", $"Markdown file '{command.JsonFilePath}' was not found.", ErrorType.NotFound);
            rawFragment = (await File.ReadAllTextAsync(command.JsonFilePath, ct)).TrimStart('\uFEFF');
            if (!hasBaseOverride)
                baseDir = Path.GetDirectoryName(Path.GetFullPath(command.JsonFilePath)) ?? baseDir;
        }

        string topic = target.EntityKind == "articleBlock"
            ? target.ArticleBlock!.Kind switch
            {
                ArticleBlockKind.Image => "image",
                ArticleBlockKind.Callout => "callout",
                ArticleBlockKind.Table => "table",
                ArticleBlockKind.DiagramExplore => "diagram-explore",
                ArticleBlockKind.Reveal => "reveal",
                _ => "text"
            }
            : Question.ToWireString(target.Question!.Type);

        var fragRes = await specLoader.ParseFragmentAsync(
            topic,
            rawFragment,
            command.MarkdownSubtype,
            command.AttachedImagePath,
            cancellationToken: ct);
        if (!fragRes.IsSuccess) return fragRes.Error!;
        var spec = fragRes.Value;

        var existingAssets = WorkspaceApplyHandler.CaptureExistingAssets(target.StorageDirectory);
        bool persisted = false;
        try
        {
            if (target.EntityKind == "articleBlock")
            {
                if (spec.Blocks is not { Count: 1 })
                    return new Error("Patch.InvalidMarkdownFragment", $"Expected exactly 1 '{topic}' article block in Markdown fragment.", ErrorType.Validation);

                var bSpec = spec.Blocks[0];
                if (!string.Equals(bSpec.Kind, topic, StringComparison.OrdinalIgnoreCase))
                    return new Error("Patch.KindMismatch", $"Target block '{target.EntityId}' is '{topic}', cannot patch with '{bSpec.Kind}'.", ErrorType.Validation);

                var effectiveBlockRef = !string.IsNullOrWhiteSpace(bSpec.Ref) ? bSpec.Ref : target.ArticleBlock!.RefKey;
                if (!string.IsNullOrWhiteSpace(effectiveBlockRef))
                {
                    var refCheckRes = ApplyRefToSessionEntity(
                        target.Session!,
                        JsonValue.Create(effectiveBlockRef),
                        target.ArticleBlock!.Id,
                        _ => Result.Success());
                    if (!refCheckRes.IsSuccess) return refCheckRes.Error!;
                }

                var matBlockRes = await MaterializeReplacementBlockAsync(target.ArticleBlock!, bSpec, effectiveBlockRef, target.StorageDirectory, baseDir, ct);
                if (!matBlockRes.IsSuccess) return matBlockRes.Error!;

                var repRes = target.Component!.ReplaceBlockAt(target.ArticleBlock!.Id, matBlockRes.Value);
                if (!repRes.IsSuccess) return repRes.Error!;
                await repository.SaveSessionAsync(target.Session!, ct);
                persisted = true;
                return new PatchEntityResponse(target.EntityId, target.EntityKind, target.WorkspaceId, UpdatedFields: ["markdown"]);
            }

            if (spec.Questions is not { Count: 1 })
                return new Error("Patch.InvalidMarkdownFragment", $"Expected exactly 1 '{topic}' question in Markdown fragment.", ErrorType.Validation);

            var qSpec = spec.Questions[0];
            if (!string.Equals(qSpec.Type, topic, StringComparison.OrdinalIgnoreCase))
                return new Error("Patch.KindMismatch", $"Target question '{target.EntityId}' is '{topic}', cannot patch with '{qSpec.Type}'.", ErrorType.Validation);

            var effectiveRef = !string.IsNullOrWhiteSpace(qSpec.Ref) ? qSpec.Ref : target.Question!.RefKey;
            var effectiveOverrides = qSpec.LayoutOverrides is { Count: > 0 }
                ? qSpec.LayoutOverrides
                : (target.Question!.LayoutOverrides.Count > 0
                    ? new Dictionary<string, string>(target.Question.LayoutOverrides, StringComparer.OrdinalIgnoreCase)
                    : null);
            var effectiveQSpec = qSpec with { Ref = effectiveRef, LayoutOverrides = effectiveOverrides };

            if (!string.IsNullOrWhiteSpace(effectiveRef))
            {
                if (target.Session is not null)
                {
                    var refCheckRes = ApplyRefToSessionEntity(
                        target.Session,
                        JsonValue.Create(effectiveRef),
                        target.Question!.Id,
                        _ => Result.Success());
                    if (!refCheckRes.IsSuccess) return refCheckRes.Error!;
                }
                else if (target.Quiz is not null)
                {
                    var normRes = RefKeyValidator.ValidateAndNormalize(effectiveRef);
                    if (!normRes.IsSuccess) return normRes.Error!;
                    if (normRes.Value is not null &&
                        target.Quiz.Questions.Any(q => q.Id != target.Question!.Id && string.Equals(q.RefKey, normRes.Value, StringComparison.Ordinal)))
                    {
                        return AddressErrors.DuplicateRef(normRes.Value);
                    }
                }
            }

            var matQRes = await JsonQuestionMaterializer.MaterializeAsync(
                target.Question!.Id,
                target.Quiz!.Id,
                target.Question.Index,
                effectiveQSpec,
                baseDir,
                target.StorageDirectory,
                contentInspector,
                ct,
                baseDir,
                workingDirectoryProvider.GetCurrentDirectory());
            if (!matQRes.IsSuccess) return matQRes.Error!;

            var repQRes = target.Quiz.ReplaceQuestionAt(target.Question.Id, matQRes.Value);
            if (!repQRes.IsSuccess) return repQRes.Error!;

            if (target.Session is not null)
                await repository.SaveSessionAsync(target.Session, ct);
            else
                await repository.SaveQuizAsync(target.Quiz, ct);

            persisted = true;
            return new PatchEntityResponse(target.EntityId, target.EntityKind, target.WorkspaceId, UpdatedFields: ["markdown"]);
        }
        finally
        {
            if (!persisted)
                WorkspaceApplyHandler.CleanupNewlyAddedAssets(target.StorageDirectory, existingAssets);
        }
    }

    private async Task<Result<ArticleBlock>> MaterializeReplacementBlockAsync(
        ArticleBlock existing,
        DeclarativeArticleBlockSpec spec,
        string? targetRefKey,
        string storageDir,
        string baseDir,
        CancellationToken ct)
    {
        var refKey = targetRefKey;
        switch (existing.Kind)
        {
            case ArticleBlockKind.Text:
            {
                var r = ArticleBlock.CreateText(existing.Id, existing.ComponentId, spec.Text ?? string.Empty);
                if (!r.IsSuccess) return r.Error!;
                r.Value.SetRefKey(refKey);
                return r.Value;
            }
            case ArticleBlockKind.Image:
            {
                var imgRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(spec.ImagePath, baseDir, storageDir, contentInspector, ct, baseDir, workingDirectoryProvider.GetCurrentDirectory());
                if (!imgRes.IsSuccess) return imgRes.Error!;
                if (string.IsNullOrWhiteSpace(imgRes.Value)) return ArticleErrors.EmptyImagePath();
                var block = ArticleBlock.CreateImage(existing.Id, existing.ComponentId, imgRes.Value, spec.Caption, spec.Alt);
                block.SetRefKey(refKey);
                return block;
            }
            case ArticleBlockKind.Callout:
            {
                CalloutTone tone = CalloutTone.Pearl;
                if (!string.IsNullOrWhiteSpace(spec.Tone) && !ArticleBlock.TryParseCalloutTone(spec.Tone, out tone))
                    return ArticleErrors.InvalidCalloutTone(spec.Tone);
                var r = ArticleBlock.CreateCallout(existing.Id, existing.ComponentId, tone, spec.Text ?? string.Empty, spec.Title);
                if (!r.IsSuccess) return r.Error!;
                r.Value.SetRefKey(refKey);
                return r.Value;
            }
            case ArticleBlockKind.Table:
            {
                var r = ArticleBlock.CreateTable(existing.Id, existing.ComponentId, spec.PayloadJson ?? string.Empty, spec.Title);
                if (!r.IsSuccess) return r.Error!;
                r.Value.SetRefKey(refKey);
                return r.Value;
            }
            case ArticleBlockKind.DiagramExplore:
            {
                if (!Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(spec.PayloadJson, out var diag) || diag is null)
                    return ArticleErrors.InvalidDiagramExplorePayload("Invalid diagram-explore Markdown.");
                var rawDiagImg = !string.IsNullOrWhiteSpace(diag.ImagePath) ? diag.ImagePath : spec.ImagePath;
                var imgRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(rawDiagImg, baseDir, storageDir, contentInspector, ct, baseDir, workingDirectoryProvider.GetCurrentDirectory());
                if (!imgRes.IsSuccess) return imgRes.Error!;
                if (string.IsNullOrWhiteSpace(imgRes.Value)) return ArticleErrors.EmptyImagePath();

                var diagTitle = diag.Title ?? spec.Title;
                var diagCaption = diag.Caption ?? spec.Caption;
                var canonicalRes = await DiagramExploreMaterializer.MaterializeCanonicalPayloadAsync(
                    diag, imgRes.Value, diagTitle, diagCaption, baseDir, baseDir,
                    workingDirectoryProvider.GetCurrentDirectory(), ct);
                if (!canonicalRes.IsSuccess) return canonicalRes.Error!;
                var r = ArticleBlock.CreateDiagramExplore(existing.Id, existing.ComponentId, imgRes.Value, canonicalRes.Value, diagTitle, diagCaption, spec.Alt);
                if (!r.IsSuccess) return r.Error!;
                r.Value.SetRefKey(refKey);
                return r.Value;
            }
            case ArticleBlockKind.Reveal:
            {
                var r = ArticleBlock.CreateReveal(existing.Id, existing.ComponentId, spec.PayloadJson ?? string.Empty, spec.Title);
                if (!r.IsSuccess) return r.Error!;
                r.Value.SetRefKey(refKey);
                return r.Value;
            }
            default:
                return ArticleErrors.WrongBlockKind(existing.Id, existing.Kind.ToString());
        }
    }

    private static string GetSchemaKey(ResolvedEntity target) => target.EntityKind switch
    {
        "articleBlock" => target.ArticleBlock!.Kind switch
        {
            ArticleBlockKind.Image => "articleBlock:image",
            ArticleBlockKind.Callout => "articleBlock:callout",
            ArticleBlockKind.Table => "articleBlock:table",
            ArticleBlockKind.DiagramExplore => "articleBlock:diagram-explore",
            ArticleBlockKind.Reveal => "articleBlock:reveal",
            _ => "articleBlock:text"
        },
        "question" => $"question:{Question.ToWireString(target.Question!.Type)}",
        _ => target.EntityKind
    };

    private static Result ApplySetPair(JsonObject root, IContentSpecModule? specModule, string keyPath, string rawVal)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
            return new Error("Patch.InvalidSet", "Invalid --set key: key path cannot be empty.", ErrorType.Validation);

        var dot = keyPath.IndexOf('.');
        if (dot < 0)
        {
            var parsedVal = ParseSetValueForField(specModule, keyPath, null, rawVal);
            var existingKey = FindKeyIgnoreCase(root, keyPath);
            root[existingKey ?? keyPath] = parsedVal;
            return Result.Success();
        }

        var parentKey = keyPath[..dot].Trim();
        var childKey = keyPath[(dot + 1)..].Trim();
        if (string.IsNullOrEmpty(parentKey) || string.IsNullOrEmpty(childKey))
            return new Error("Patch.InvalidSet", $"Invalid dotted --set key '{keyPath}'. Both parent and child segments must be non-empty.", ErrorType.Validation);

        var parsedNestedVal = ParseSetValueForField(specModule, parentKey, childKey, rawVal);

        var existingParentKey = FindKeyIgnoreCase(root, parentKey);
        var effectiveParentKey = existingParentKey ?? parentKey;
        if (root[effectiveParentKey] is not JsonObject childObj)
        {
            childObj = [];
            root[effectiveParentKey] = childObj;
        }

        var existingChildKey = FindKeyIgnoreCase(childObj, childKey);
        childObj[existingChildKey ?? childKey] = parsedNestedVal;
        return Result.Success();
    }

    private static string? FindKeyIgnoreCase(JsonObject obj, string targetKey)
    {
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, targetKey, StringComparison.OrdinalIgnoreCase))
                return kv.Key;
        }
        return null;
    }

    private static JsonNode? ParseSetValueForField(IContentSpecModule? specModule, string topKey, string? childKey, string rawVal)
    {
        var trimmed = rawVal.Trim();
        var topLower = topKey.ToLowerInvariant();
        var childLower = childKey?.ToLowerInvariant();

        if (childLower is not null)
        {
            return string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase)
                ? null
                : JsonValue.Create(rawVal);
        }

        if (specModule is not null && specModule.TryParsePatchSetValue(topLower, rawVal, out var specVal))
            return specVal;

        if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
            return null;

        if (topLower is "options" or "layoutoverrides" or "front" or "back" or "headers" or "alignments" or "rows" or "steps" or "boxes" or "distractors" or "hotspots" or "buckets" or "items" or "pairs" or "questions" or "links")
        {
            if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
            {
                try { return JsonNode.Parse(trimmed); } catch { }
            }
            return JsonValue.Create(rawVal);
        }

        return JsonValue.Create(rawVal);
    }

    private static Result ApplySessionPatch(StudySession session, JsonObject patch)
    {
        if (TryGetProp(patch, "name", out var nameNode))
        {
            if (nameNode is null || nameNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'name' must be a non-empty string.", ErrorType.Validation, Path: "name");
            var res = session.SetName(nameNode.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        if (TryGetProp(patch, "description", out var descNode))
        {
            if (descNode is not null && descNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'description' must be a string or null.", ErrorType.Validation, Path: "description");
            session.SetDescription(descNode?.GetValue<string>() ?? string.Empty);
        }
        return Result.Success();
    }

    private static Result ApplyQuizPatch(Quiz quiz, JsonObject patch)
    {
        if (TryGetProp(patch, "name", out var nameNode))
        {
            if (nameNode is null || nameNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'name' must be a non-empty string.", ErrorType.Validation, Path: "name");
            var res = quiz.SetName(nameNode.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        if (TryGetProp(patch, "description", out var descNode))
        {
            if (descNode is not null && descNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'description' must be a string or null.", ErrorType.Validation, Path: "description");
            quiz.SetDescription(descNode?.GetValue<string>() ?? string.Empty);
        }
        return Result.Success();
    }

    private async Task<Result> ApplyComponentPatchAsync(
        StudySession session,
        SessionComponent comp,
        string storageDir,
        string jsonDir,
        JsonObject patch,
        CancellationToken ct)
    {
        if (TryGetProp(patch, "title", out var titleNode))
        {
            if (titleNode is null || titleNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'title' must be a non-empty string.", ErrorType.Validation, Path: "title");
            var res = comp.SetTitle(titleNode.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        if (TryGetProp(patch, "ref", out var refNode))
        {
            var res = ApplyRefToSessionEntity(session, refNode, comp.Id, comp.SetRefKey);
            if (!res.IsSuccess) return res.Error!;
        }
        if (TryGetProp(patch, "layoutOverrides", out var ovNode))
        {
            if (ovNode is not JsonObject ovObj)
                return new Error("Patch.InvalidValue", "'layoutOverrides' must be a JSON object.", ErrorType.Validation, Path: "layoutOverrides");
            foreach (var kv in ovObj)
            {
                if (kv.Value is null)
                {
                    comp.RemoveLayoutOverride(kv.Key);
                }
                else
                {
                    var res = comp.SetLayoutOverride(kv.Key, kv.Value.ToString());
                    if (!res.IsSuccess) return res.Error!;
                }
            }
        }
        if (TryGetProp(patch, "links", out var linksNode))
        {
            if (comp.Kind != ComponentKind.Article)
                return ComponentErrors.WrongKind(comp.Id, "article");

            if (linksNode is not JsonArray linksArr)
                return new Error("Patch.InvalidValue", "'links' must be a JSON array of link card objects.", ErrorType.Validation, Path: "links");

            var cards = new List<ArticleLinkCard>(linksArr.Count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < linksArr.Count; i++)
            {
                if (linksArr[i] is not JsonObject cardObj)
                    return new Error("Patch.InvalidValue", $"Link card at index {i} must be a JSON object.", ErrorType.Validation, Path: $"links[{i}]");

                foreach (var kv in cardObj)
                {
                    if (!string.Equals(kv.Key, "id", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(kv.Key, "title", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(kv.Key, "text", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(kv.Key, "imagePath", StringComparison.OrdinalIgnoreCase))
                    {
                        return new Error("Patch.InvalidValue", $"Unknown property '{kv.Key}' on link card at index {i}. Allowed: id, title, text, imagePath.", ErrorType.Validation, Path: $"links[{i}].{kv.Key}");
                    }
                }

                if (!TryReadRequiredString(cardObj, "id", out var rawId, out var idErr))
                    return idErr ?? new Error("Patch.InvalidValue", $"Link card at index {i} requires a non-empty 'id'.", ErrorType.Validation, Path: $"links[{i}].id");

                var normIdRes = ArticleLinkRules.ValidateAndNormalizeCardId(rawId);
                if (!normIdRes.IsSuccess || string.IsNullOrWhiteSpace(normIdRes.Value))
                    return normIdRes.Error ?? new Error("ArticleLink.InvalidId", $"Invalid link card id '{rawId}'.", ErrorType.Validation, Path: $"links[{i}].id");

                if (!seenIds.Add(normIdRes.Value))
                    return new Error("Json.DuplicateLinkId", $"Duplicate link card id '{normIdRes.Value}' in 'links'.", ErrorType.Conflict, Path: $"links[{i}].id");

                string? title = null;
                if (TryReadNullableString(cardObj, "title", out var tVal, out var tErr)) title = tVal;
                else if (tErr is not null) return tErr;

                string? text = null;
                if (TryReadNullableString(cardObj, "text", out var txtVal, out var txtErr)) text = txtVal;
                else if (txtErr is not null) return txtErr;

                string? imagePath = null;
                if (TryGetProp(cardObj, "imagePath", out var imgNode))
                {
                    var imgRes = await TryCopyPatchedImageAsync(imgNode, $"links[{i}].imagePath", allowNull: true, "Link card 'imagePath' must be a string or null.", storageDir, jsonDir, ct);
                    if (!imgRes.IsSuccess) return imgRes.Error!;
                    imagePath = imgRes.Value;
                }

                if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imagePath))
                    return new Error("ArticleLink.EmptyContent", $"Link card '{normIdRes.Value}' must specify 'text', 'imagePath', or both.", ErrorType.Validation, Path: $"links[{i}]");

                cards.Add(new ArticleLinkCard(normIdRes.Value, title, text, imagePath));
            }

            var setLinksRes = comp.SetLinkCards(cards);
            if (!setLinksRes.IsSuccess) return setLinksRes.Error!;
        }
        return Result.Success();
    }

    private async Task<Result> ApplyBlockPatchAsync(
        StudySession session,
        ArticleBlock block,
        string storageDir,
        string jsonDir,
        JsonObject patch,
        CancellationToken ct)
    {
        if (TryGetProp(patch, "ref", out var refNode))
        {
            var res = ApplyRefToSessionEntity(session, refNode, block.Id, block.SetRefKey);
            if (!res.IsSuccess) return res.Error!;
        }
        if (!_specRegistry.TryGetByBlockKind(block.Kind, out var module))
            return ArticleErrors.WrongBlockKind(block.Id, block.Kind.ToString());

        return await module.PatchBlockAsync(block, patch, CreatePatchContext(storageDir, jsonDir), ct);
    }

    private async Task<Result<string?>> TryCopyPatchedImageAsync(
        JsonNode? imgNode,
        string path,
        bool allowNull,
        string invalidMsg,
        string storageDir,
        string jsonDir,
        CancellationToken ct,
        bool treatWhitespaceAsNull = true)
    {
        if (imgNode is null)
            return allowNull ? (string?)null : new Error("Patch.InvalidValue", invalidMsg, ErrorType.Validation, Path: path);
        if (imgNode.GetValueKind() != JsonValueKind.String)
            return new Error("Patch.InvalidValue", allowNull ? "'imagePath' must be a string or null." : invalidMsg, ErrorType.Validation, Path: path);

        var rawImg = imgNode.GetValue<string>();
        if (string.IsNullOrWhiteSpace(rawImg))
            return allowNull && treatWhitespaceAsNull ? (string?)null : new Error("Patch.InvalidValue", invalidMsg, ErrorType.Validation, Path: path);

        var copyRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(
            rawImg, jsonDir, storageDir, contentInspector, ct,
            workspaceCwdDirectory: workingDirectoryProvider.GetCurrentDirectory());
        if (!copyRes.IsSuccess) return copyRes.Error!;
        if (!allowNull && string.IsNullOrWhiteSpace(copyRes.Value))
            return new Error("Patch.InvalidValue", "'imagePath' must resolve to a valid image.", ErrorType.Validation, Path: path);
        return copyRes.Value;
    }


    private async Task<Result> ApplyQuestionPatchAsync(ResolvedEntity target, string jsonDir, JsonObject patch, CancellationToken ct)
    {
        var question = target.Question!;
        if (TryGetProp(patch, "ref", out var refNode))
        {
            var refRes = target.Session is not null
                ? ApplyRefToSessionEntity(target.Session, refNode, question.Id, question.SetRefKey)
                : ApplyRefToQuizQuestion(target.Quiz!, refNode, question);
            if (!refRes.IsSuccess) return refRes.Error!;
        }

        if (TryGetProp(patch, "layoutOverrides", out var ovNode))
        {
            if (ovNode is not JsonObject ovObj)
                return new Error("Patch.InvalidValue", "'layoutOverrides' must be a JSON object.", ErrorType.Validation, Path: "layoutOverrides");
            foreach (var kv in ovObj)
            {
                if (kv.Value is null)
                {
                    question.RemoveLayoutOverride(kv.Key);
                }
                else
                {
                    var res = question.SetLayoutOverride(kv.Key, kv.Value.ToString());
                    if (!res.IsSuccess) return res.Error!;
                }
            }
        }

        if (!_specRegistry.TryGetByQuestionType(question.Type, out var module))
            return new Error("Patch.UnsupportedTarget", $"Unsupported question type '{question.Type}'.", ErrorType.Validation);

        return await module.PatchQuestionAsync(question, patch, CreatePatchContext(target.StorageDirectory, jsonDir), ct);
    }


    private static Result ApplyRefToSessionEntity(StudySession session, JsonNode? refNode, string selfId, Func<string?, Result> setRef)
    {
        if (refNode is not null && refNode.GetValueKind() != JsonValueKind.String)
            return new Error("Patch.InvalidValue", "'ref' must be a string or null.", ErrorType.Validation, Path: "ref");

        var raw = refNode?.GetValue<string>();
        var normRes = RefKeyValidator.ValidateAndNormalize(raw);
        if (!normRes.IsSuccess) return normRes.Error!;
        if (normRes.Value is not null)
        {
            foreach (var c in session.Components)
            {
                if (c.Id != selfId && string.Equals(c.RefKey, normRes.Value, StringComparison.Ordinal))
                    return AddressErrors.DuplicateRef(normRes.Value);
                foreach (var b in c.ArticleBlocks)
                    if (b.Id != selfId && string.Equals(b.RefKey, normRes.Value, StringComparison.Ordinal))
                        return AddressErrors.DuplicateRef(normRes.Value);
                if (c.Quiz is not null)
                    foreach (var q in c.Quiz.Questions)
                        if (q.Id != selfId && string.Equals(q.RefKey, normRes.Value, StringComparison.Ordinal))
                            return AddressErrors.DuplicateRef(normRes.Value);
            }
        }
        return setRef(raw);
    }

    private static Result ApplyRefToQuizQuestion(Quiz quiz, JsonNode? refNode, Question self)
    {
        if (refNode is not null && refNode.GetValueKind() != JsonValueKind.String)
            return new Error("Patch.InvalidValue", "'ref' must be a string or null.", ErrorType.Validation, Path: "ref");

        var raw = refNode?.GetValue<string>();
        var normRes = RefKeyValidator.ValidateAndNormalize(raw);
        if (!normRes.IsSuccess) return normRes.Error!;
        if (normRes.Value is not null && quiz.Questions.Any(q => q.Id != self.Id && string.Equals(q.RefKey, normRes.Value, StringComparison.Ordinal)))
            return AddressErrors.DuplicateRef(normRes.Value);
        return self.SetRefKey(raw);
    }

    private async Task<Result<int>> ApplyMoveToAsync(
        ResolvedEntity target,
        string rawTargetSpec,
        int? explicitIndex,
        CancellationToken ct)
    {
        if (target.EntityKind is not ("articleBlock" or "question") || target.Session is null || target.Component is null)
            return new Error("Patch.UnsupportedMove", "Cross-component '--to' only supports article blocks or session quiz questions.", ErrorType.Validation);

        string targetCompAddr = rawTargetSpec.Trim();
        int? targetIndex = explicitIndex;

        if (!targetIndex.HasValue)
        {
            int lastColon = targetCompAddr.LastIndexOf(':');
            if (lastColon > 1 && lastColon < targetCompAddr.Length - 1)
            {
                var suffix = targetCompAddr[(lastColon + 1)..];
                if (!suffix.Contains('\\') && !suffix.Contains('/') && int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedIdx))
                {
                    targetCompAddr = targetCompAddr[..lastColon];
                    targetIndex = parsedIdx;
                }
            }
        }

        var dstRes = await addressResolver.ResolveAsync(targetCompAddr, ct);
        if (!dstRes.IsSuccess) return dstRes.Error!;
        var dst = dstRes.Value;

        if (dst.EntityKind != "component" || dst.Component is null || dst.Session is null)
            return new Error("Patch.InvalidTarget", $"Target '--to' address '{targetCompAddr}' must resolve to a session component.", ErrorType.Validation);
        if (!string.Equals(dst.Session.Id, target.Session.Id, StringComparison.Ordinal))
            return new Error("Patch.CrossWorkspaceMove", $"Target component '{dst.Component.Id}' belongs to a different session.", ErrorType.Validation);

        return target.EntityKind == "articleBlock"
            ? target.Session.TransferBlock(target.EntityId, target.Component.Id, dst.Component.Id, targetIndex)
            : target.Session.TransferQuestion(target.EntityId, target.Component.Id, dst.Component.Id, targetIndex);
    }

    private static Result ApplyExactOrder(ResolvedEntity target, IReadOnlyList<string> rawEntries)
    {
        static string NormalizeToken(string raw) => raw.Trim().TrimStart('#');

        switch (target.EntityKind)
        {
            case "session":
            {
                var session = target.Session!;
                var resolved = rawEntries.Select(entry =>
                {
                    var tok = NormalizeToken(entry);
                    return session.Components.FirstOrDefault(c =>
                        string.Equals(c.Id, tok, StringComparison.Ordinal) ||
                        string.Equals(c.RefKey, tok, StringComparison.OrdinalIgnoreCase))?.Id ?? tok;
                }).ToList();
                return session.ReorderComponentsExact(resolved);
            }
            case "component":
            {
                var comp = target.Component!;
                if (comp.Kind == ComponentKind.Article)
                {
                    var resolved = rawEntries.Select(entry =>
                    {
                        var tok = NormalizeToken(entry);
                        return comp.ArticleBlocks.FirstOrDefault(b =>
                            string.Equals(b.Id, tok, StringComparison.Ordinal) ||
                            string.Equals(b.RefKey, tok, StringComparison.OrdinalIgnoreCase))?.Id ?? tok;
                    }).ToList();
                    return comp.ReorderBlocksExact(resolved);
                }

                var qResolved = rawEntries.Select(entry =>
                {
                    var tok = NormalizeToken(entry);
                    return comp.Quiz!.Questions.FirstOrDefault(q =>
                        string.Equals(q.Id, tok, StringComparison.Ordinal) ||
                        string.Equals(q.RefKey, tok, StringComparison.OrdinalIgnoreCase))?.Id ?? tok;
                }).ToList();
                return comp.Quiz!.ReorderQuestionsExact(qResolved);
            }
            case "quiz":
            {
                var quiz = target.Quiz!;
                var resolved = rawEntries.Select(entry =>
                {
                    var tok = NormalizeToken(entry);
                    return quiz.Questions.FirstOrDefault(q =>
                        string.Equals(q.Id, tok, StringComparison.Ordinal) ||
                        string.Equals(q.RefKey, tok, StringComparison.OrdinalIgnoreCase))?.Id ?? tok;
                }).ToList();
                return quiz.ReorderQuestionsExact(resolved);
            }
            default:
                return new Error("Patch.UnsupportedOrder", $"Option '--order' only supports session, component, or quiz containers (got '{target.EntityKind}').", ErrorType.Validation);
        }
    }

    private static Result<int> ApplyMove(ResolvedEntity target, string moveSpec)
    {
        var colon = moveSpec.IndexOf(':');
        if (colon <= 0 || !int.TryParse(moveSpec[..colon], out int index))
            return new Error("Patch.InvalidMove", $"Invalid --move '{moveSpec}'. Expected <index>:<shift|exchange>.", ErrorType.Validation);

        var modeRaw = moveSpec[(colon + 1)..].Trim().ToLowerInvariant();
        if (modeRaw is not ("shift" or "exchange"))
            return new Error("Patch.InvalidMove", $"Invalid move mode '{modeRaw}'. Use 'shift' or 'exchange'.", ErrorType.Validation);

        var mode = modeRaw == "shift" ? ReorderMode.Shift : ReorderMode.Exchange;
        switch (target.EntityKind)
        {
            case "component":
            {
                var res = target.Session!.ReorderComponent(target.EntityId, index, mode);
                return res.IsSuccess ? target.Component!.Index : res.Error!;
            }
            case "articleBlock":
            {
                var res = target.Component!.ReorderBlock(target.EntityId, index, mode);
                return res.IsSuccess ? target.ArticleBlock!.Index : res.Error!;
            }
            case "question":
            {
                var res = target.Quiz!.ReorderQuestion(target.EntityId, index, mode);
                return res.IsSuccess ? target.Question!.Index : res.Error!;
            }
            default:
                return new Error("Patch.UnsupportedMove", $"Cannot move entity kind '{target.EntityKind}'.", ErrorType.Validation);
        }
    }

    private static Error NormalizeCaseSubQuestionError(Error error)
    {
        if (string.IsNullOrWhiteSpace(error.Path))
            return error;

        var path = error.Path;
        if (path.StartsWith("$.questions[0].", StringComparison.Ordinal))
            path = "$." + path["$.questions[0].".Length..];
        else if (path.StartsWith("questions[0].", StringComparison.Ordinal))
            path = path["questions[0].".Length..];

        return string.Equals(path, error.Path, StringComparison.Ordinal)
            ? error
            : error with { Path = path };
    }

}
