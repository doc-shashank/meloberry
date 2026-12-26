using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

internal static class DraftValidationHelpers
{
    public static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.StrictCamelCase;

    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"
    };

    public static Result<string> ResolveExistingWorkspace(IWorkingDirectoryProvider wd, string? explicitPath)
    {
        var fullWs = Path.TrimEndingDirectorySeparator(wd.NormalizeDirectoryPath(explicitPath));
        if (!wd.DirectoryExists(fullWs))
            return DraftErrors.WorkspaceNotFound(fullWs);
        return fullWs;
    }

    public static Result<string> ValidateAndNormalizeWorkspaceFile(
        IWorkingDirectoryProvider wd,
        string fullWs,
        string? rawPath,
        bool isImage,
        bool requireExists)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return DraftErrors.InvalidPath(rawPath ?? string.Empty, "Path cannot be empty.");

        if (!PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawPath, out var resolvedFull))
            return DraftErrors.InvalidPath(rawPath, "Path escapes the active workspace directory.");

        var ext = Path.GetExtension(resolvedFull);
        var allowed = isImage ? ImageExtensions : MarkdownExtensions;
        if (string.IsNullOrWhiteSpace(ext) || !allowed.Contains(ext))
        {
            var expected = isImage
                ? ".png, .jpg, .jpeg, .gif, .webp, .bmp, or .svg"
                : ".md or .markdown";
            return DraftErrors.InvalidExtension(rawPath, expected);
        }

        if (requireExists && !wd.FileExists(resolvedFull))
            return DraftErrors.FileNotFound(rawPath);

        return Path.GetRelativePath(fullWs, resolvedFull).Replace('\\', '/');
    }

    public static Result<JsonElement> NormalizeDataObjectFilePaths(
        IWorkingDirectoryProvider wd,
        string fullWs,
        JsonElement data,
        bool requireExists)
    {
        var node = JsonNode.Parse(data.GetRawText());
        if (node is not JsonObject rootObj)
            return DraftErrors.InvalidDraft("Spec content 'data' must be a JSON object.");

        var normRes = NormalizeNodePathsRecursive(wd, fullWs, rootObj, requireExists);
        if (!normRes.IsSuccess) return normRes.Error!;

        using var doc = JsonDocument.Parse(rootObj.ToJsonString());
        return doc.RootElement.Clone();
    }

    public static Result<WorkspaceDraftSnapshot> NormalizeSnapshotFilePaths(
        IWorkingDirectoryProvider wd,
        string fullWs,
        WorkspaceDraftSnapshot snapshot,
        bool requireExists,
        IReadOnlySet<string>? activeComponentIds = null)
    {
        if (snapshot.Components is null || snapshot.Components.Count == 0)
            return snapshot;

        var updatedComponents = new List<BlueprintComponent>(snapshot.Components.Count);
        foreach (var comp in snapshot.Components)
        {
            bool shouldValidate = activeComponentIds is null || activeComponentIds.Contains(comp.Id);
            if (comp.OrderedItems is null || comp.OrderedItems.Count == 0)
            {
                updatedComponents.Add(comp);
                continue;
            }

            var updatedItems = new List<BlueprintSpecInstance>(comp.OrderedItems.Count);
            foreach (var inst in comp.OrderedItems)
            {
                var content = inst.Content;
                if (content is null || !shouldValidate)
                {
                    updatedItems.Add(inst);
                    continue;
                }

                string? normalizedBody = content.BodyFile;
                JsonElement? normalizedData = content.Data;

                if (content.Mode == BlueprintContentMode.BodyFile && !string.IsNullOrWhiteSpace(content.BodyFile))
                {
                    var mdRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, content.BodyFile, isImage: false, requireExists: requireExists);
                    if (!mdRes.IsSuccess) return mdRes.Error!;
                    normalizedBody = mdRes.Value;
                }

                if (content.Data is { ValueKind: JsonValueKind.Object } dataObj)
                {
                    var dataRes = NormalizeDataObjectFilePaths(wd, fullWs, dataObj, requireExists: requireExists);
                    if (!dataRes.IsSuccess) return dataRes.Error!;
                    normalizedData = dataRes.Value;
                }

                updatedItems.Add(inst with
                {
                    Content = content with
                    {
                        BodyFile = normalizedBody,
                        Data = normalizedData
                    }
                });
            }

            updatedComponents.Add(comp with { OrderedItems = updatedItems });
        }

        return snapshot with { Components = updatedComponents };
    }

    private static Result NormalizeNodePathsRecursive(
        IWorkingDirectoryProvider wd,
        string fullWs,
        JsonNode? node,
        bool requireExists)
    {
        if (node is JsonObject obj)
        {
            var keys = obj.Select(kv => kv.Key).ToList();
            foreach (var key in keys)
            {
                var child = obj[key];
                if (key == "imagePath" && child is JsonValue jv && jv.TryGetValue<string>(out var rawImg) && !string.IsNullOrWhiteSpace(rawImg))
                {
                    if (PathConfinement.IsPlaceholderAssetPath(rawImg))
                    {
                        obj[key] = PathConfinement.PlaceholderAssetPath;
                        continue;
                    }
                    var imgRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, rawImg, isImage: true, requireExists: requireExists);
                    if (!imgRes.IsSuccess) return imgRes.Error!;
                    obj[key] = imgRes.Value;
                }
                else if (key == "masksPath" && child is JsonValue mv && mv.TryGetValue<string>(out var rawMask) && !string.IsNullOrWhiteSpace(rawMask))
                {
                    if (!PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawMask, out var resolvedMask))
                        return DraftErrors.InvalidPath(rawMask, "Masks sidecar path escapes the active workspace directory.");
                    if (!resolvedMask.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        return DraftErrors.InvalidExtension(rawMask, ".meta.json or .json");
                    if (requireExists && !wd.FileExists(resolvedMask))
                        return DraftErrors.FileNotFound(rawMask);
                    obj[key] = Path.GetRelativePath(fullWs, resolvedMask).Replace('\\', '/');
                }
                else
                {
                    var sub = NormalizeNodePathsRecursive(wd, fullWs, child, requireExists);
                    if (!sub.IsSuccess) return sub.Error!;
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var sub = NormalizeNodePathsRecursive(wd, fullWs, item, requireExists);
                if (!sub.IsSuccess) return sub.Error!;
            }
        }

        return Result.Success();
    }

    public static WorkspaceDraft ProjectDocumentToDraft(SessionIrDocument doc, string workspaceDir)
    {
        var components = doc.Components.Select(c => new BlueprintComponent(
            Id: c.Id,
            Kind: string.Equals(c.Kind, "quiz", StringComparison.OrdinalIgnoreCase)
                ? BlueprintComponentKind.Quiz
                : (string.Equals(c.Kind, "caseStudy", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Kind, "case-study", StringComparison.OrdinalIgnoreCase)
                    ? BlueprintComponentKind.CaseStudy
                    : BlueprintComponentKind.Article),
            Title: c.Title,
            OrderedItems: c.Specs.Select(s =>
            {
                BlueprintContentSource content;
                if (!string.IsNullOrWhiteSpace(s.BodyFile))
                    content = new BlueprintContentSource(BlueprintContentMode.BodyFile, Data: s.Data, BodyFile: s.BodyFile);
                else if (s.Data is not null)
                    content = new BlueprintContentSource(BlueprintContentMode.Data, Data: s.Data);
                else
                    content = new BlueprintContentSource(BlueprintContentMode.None);

                return new BlueprintSpecInstance(
                    Id: s.Id,
                    Topic: s.Topic,
                    InstanceNumber: s.InstanceNumber,
                    Subtype: s.Subtype,
                    Content: content,
                    Notes: s.Notes);
            }).ToList())).ToList();

        return WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Title: doc.Title,
            Description: doc.Description,
            WorkingDirectory: workspaceDir,
            Components: components), workingDirectoryOverride: workspaceDir);
    }
}
