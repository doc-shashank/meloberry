using Meloberry.Domain.Common;
using Meloberry.Domain.Presets;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Domain.Drafts;

public sealed class WorkspaceDraft
{
    public static readonly IReadOnlySet<string> ArticleTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "text", "image", "callout", "table", "diagram-explore", "reveal", "link"
    };

    public static readonly IReadOnlySet<string> QuizTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mcq", "flashcard", "fill-blank", "assertion-reason", "spot-error",
        "diff", "mechanism", "relabel", "case", "classify", "match", "numeric"
    };

    private readonly List<BlueprintComponent> _components;
    private readonly List<DraftSourceAttachment> _attachments;
    private readonly List<string> _copiedFolders;

    private WorkspaceDraft(
        BlueprintContainerKind container,
        string title,
        string? description,
        DraftWorkflowMode workflowMode,
        DraftAuthoringFormat authoringFormat,
        string? workingDirectory,
        string? sourceText,
        IEnumerable<DraftSourceAttachment> attachments,
        IEnumerable<string> copiedFolders,
        IEnumerable<BlueprintComponent> components,
        bool useMelomgForPdfs,
        bool allowPlaceholdersOnFinalize,
        bool agentsMdExists)
    {
        Container = container;
        Title = title;
        Description = description;
        WorkflowMode = workflowMode;
        AuthoringFormat = authoringFormat;
        WorkingDirectory = workingDirectory;
        SourceText = sourceText;
        _attachments = attachments.ToList();
        _copiedFolders = copiedFolders.ToList();
        _components = components.ToList();
        UseMelomgForPdfs = useMelomgForPdfs;
        AllowPlaceholdersOnFinalize = allowPlaceholdersOnFinalize;
        AgentsMdExists = agentsMdExists;
    }

    public BlueprintContainerKind Container { get; private set; }
    public string Title { get; private set; }
    public string? Description { get; private set; }
    public DraftWorkflowMode WorkflowMode { get; private set; }
    public DraftAuthoringFormat AuthoringFormat { get; private set; }
    public string? WorkingDirectory { get; private set; }
    public string? SourceText { get; private set; }
    public IReadOnlyList<DraftSourceAttachment> Attachments => _attachments;
    public IReadOnlyList<string> CopiedFolders => _copiedFolders;
    public IReadOnlyList<BlueprintComponent> Components => _components;
    public bool UseMelomgForPdfs { get; private set; }
    public bool AllowPlaceholdersOnFinalize { get; private set; }
    public bool AgentsMdExists { get; private set; }

    public static WorkspaceDraft CreateDefault(string? workingDirectory = null)
    {
        var preset = BuiltInPresetsCatalog.All[0];
        var components = (preset.Components ?? [])
            .Select(NormalizeComponent)
            .ToList();

        return new WorkspaceDraft(
            container: preset.Container,
            title: preset.Name,
            description: preset.Description,
            workflowMode: DraftWorkflowMode.Direct,
            authoringFormat: DraftAuthoringFormat.MarkdownDirectory,
            workingDirectory: string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory.Trim(),
            sourceText: null,
            attachments: [],
            copiedFolders: [],
            components: components,
            useMelomgForPdfs: false,
            allowPlaceholdersOnFinalize: false,
            agentsMdExists: false);
    }

    public static WorkspaceDraft Rehydrate(WorkspaceDraftSnapshot snapshot, string? workingDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Study Module" : snapshot.Title.Trim();
        var description = string.IsNullOrWhiteSpace(snapshot.Description) ? null : snapshot.Description.Trim();
        var rawComponents = snapshot.Components is { Count: > 0 }
            ? snapshot.Components
            : BuildComponentsFromLegacySelections(snapshot.Container, title, snapshot.Selections);

        var normalizedComponents = rawComponents
            .Select((c, idx) => NormalizeComponent(c, idx + 1))
            .ToList();

        var workDir = !string.IsNullOrWhiteSpace(workingDirectoryOverride)
            ? workingDirectoryOverride.Trim()
            : (string.IsNullOrWhiteSpace(snapshot.WorkingDirectory) ? null : snapshot.WorkingDirectory.Trim());

        return new WorkspaceDraft(
            container: snapshot.Container,
            title: title,
            description: description,
            workflowMode: snapshot.WorkflowMode,
            authoringFormat: snapshot.AuthoringFormat,
            workingDirectory: workDir,
            sourceText: snapshot.SourceText,
            attachments: snapshot.Attachments ?? [],
            copiedFolders: snapshot.CopiedFolders ?? [],
            components: normalizedComponents,
            useMelomgForPdfs: snapshot.UseMelomgForPdfs,
            allowPlaceholdersOnFinalize: snapshot.AllowPlaceholdersOnFinalize,
            agentsMdExists: snapshot.AgentsMdExists);
    }

    public WorkspaceDraftSnapshot ToSnapshot(bool? agentsMdExistsOverride = null) =>
        new(
            Container: Container,
            Title: Title,
            Description: Description,
            WorkflowMode: WorkflowMode,
            AuthoringFormat: AuthoringFormat,
            WorkingDirectory: WorkingDirectory,
            SourceText: SourceText,
            Attachments: _attachments.ToList(),
            CopiedFolders: _copiedFolders.ToList(),
            Components: _components.ToList(),
            UseMelomgForPdfs: UseMelomgForPdfs,
            AllowPlaceholdersOnFinalize: AllowPlaceholdersOnFinalize,
            AgentsMdExists: agentsMdExistsOverride ?? AgentsMdExists);

    public IReadOnlyList<BlueprintComponent> ResolveActiveComponents() =>
        Container switch
        {
            BlueprintContainerKind.StandaloneArticle => _components.Where(c => c.Kind == BlueprintComponentKind.Article).Take(1).ToList(),
            BlueprintContainerKind.StandaloneQuiz => _components.Where(c => c.Kind == BlueprintComponentKind.Quiz).Take(1).ToList(),
            _ => _components.ToList()
        };

    public DraftReadinessReport EvaluateReadiness()
    {
        var active = ResolveActiveComponents();
        if (active.Count == 0)
            return new DraftReadinessReport(IsReady: false, TotalSpecs: 0, FilledSpecs: 0, MissingSpecs: 1, Components: []);

        var compReports = new List<DraftComponentReadiness>(active.Count);
        int totalSpecs = 0;
        int filledSpecs = 0;
        int missingSpecs = 0;
        bool allReady = true;

        foreach (var comp in active)
        {
            var items = comp.OrderedItems is { Count: > 0 }
                ? comp.OrderedItems
                : SpecOrderExpander.Expand(comp);

            if (items.Count == 0)
            {
                allReady = false;
                missingSpecs++;
                compReports.Add(new DraftComponentReadiness(
                    comp.Id,
                    comp.Title,
                    comp.Kind,
                    TotalSpecs: 0,
                    FilledSpecs: 0,
                    IsReady: false,
                    Specs: []));
                continue;
            }

            var specReports = new List<DraftSpecReadinessItem>(items.Count);
            int compFilled = 0;

            foreach (var inst in items)
            {
                var content = inst.Content;
                var mode = content?.Mode ?? BlueprintContentMode.None;
                var topicLower = inst.Topic.Trim().ToLowerInvariant();

                bool isFilled;
                string? reason = null;

                switch (mode)
                {
                    case BlueprintContentMode.RawText:
                        isFilled = !string.IsNullOrWhiteSpace(content?.RawText);
                        if (!isFilled) reason = "Raw text content is empty.";
                        break;

                    case BlueprintContentMode.MarkdownFile:
                        isFilled = !string.IsNullOrWhiteSpace(content?.MarkdownFilePath);
                        if (!isFilled) reason = "Markdown file path is empty.";
                        break;

                    case BlueprintContentMode.ImageFile:
                        if (string.IsNullOrWhiteSpace(content?.ImagePath))
                        {
                            isFilled = false;
                            reason = "Image file path is empty.";
                        }
                        else if (topicLower is not ("image" or "link") && string.IsNullOrWhiteSpace(content.RawText))
                        {
                            isFilled = false;
                            reason = $"Attached image on '{topicLower}' requires accompanying Markdown body text.";
                        }
                        else
                        {
                            isFilled = true;
                        }
                        break;

                    default:
                        isFilled = false;
                        reason = "No content provided.";
                        break;
                }

                totalSpecs++;
                if (isFilled)
                {
                    filledSpecs++;
                    compFilled++;
                }
                else
                {
                    missingSpecs++;
                    allReady = false;
                }

                specReports.Add(new DraftSpecReadinessItem(
                    comp.Id,
                    comp.Title,
                    inst.Id,
                    inst.Topic,
                    inst.InstanceNumber,
                    inst.Subtype,
                    isFilled,
                    mode,
                    reason));
            }

            compReports.Add(new DraftComponentReadiness(
                comp.Id,
                comp.Title,
                comp.Kind,
                TotalSpecs: items.Count,
                FilledSpecs: compFilled,
                IsReady: compFilled == items.Count,
                Specs: specReports));
        }

        return new DraftReadinessReport(
            IsReady: allReady && missingSpecs == 0,
            TotalSpecs: totalSpecs,
            FilledSpecs: filledSpecs,
            MissingSpecs: missingSpecs,
            Components: compReports);
    }

    public Result<DraftMutationOutcome> PatchMetadata(
        string? title,
        bool hasTitle,
        string? description,
        bool hasDescription,
        BlueprintContainerKind? container,
        DraftAuthoringFormat? authoringFormat,
        DraftWorkflowMode? workflowMode,
        bool? useMelomgForPdfs,
        bool? allowPlaceholdersOnFinalize,
        string? sourceText,
        bool hasSourceText)
    {
        var changed = new List<string>();

        if (hasTitle)
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Study Module" : title.Trim();
            changed.Add("title");
        }

        if (hasDescription)
        {
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            changed.Add("description");
        }

        if (container.HasValue)
        {
            Container = container.Value;
            changed.Add($"container ({FormatContainerLabel(container.Value)})");
        }

        if (authoringFormat.HasValue)
        {
            AuthoringFormat = authoringFormat.Value;
            changed.Add($"authoring format ({FormatAuthoringLabel(authoringFormat.Value)})");
        }

        if (workflowMode.HasValue)
        {
            WorkflowMode = workflowMode.Value;
            changed.Add($"workflow mode ({FormatWorkflowLabel(workflowMode.Value)})");
        }

        if (useMelomgForPdfs.HasValue)
        {
            UseMelomgForPdfs = useMelomgForPdfs.Value;
            changed.Add(useMelomgForPdfs.Value ? "enabled PDF figure extraction" : "disabled PDF figure extraction");
        }

        if (allowPlaceholdersOnFinalize.HasValue)
        {
            AllowPlaceholdersOnFinalize = allowPlaceholdersOnFinalize.Value;
            changed.Add(allowPlaceholdersOnFinalize.Value ? "enabled placeholder finalize" : "disabled placeholder finalize");
        }

        if (hasSourceText)
        {
            SourceText = string.IsNullOrEmpty(sourceText) ? null : sourceText;
            changed.Add(string.IsNullOrEmpty(sourceText) ? "cleared source text" : "updated source text");
        }

        var summary = changed.Count == 0
            ? "No draft metadata fields changed."
            : $"Updated draft {string.Join(", ", changed)}.";

        return new DraftMutationOutcome("patch-meta", summary, null, null, ToSnapshot());
    }

    public DraftMutationOutcome ReplaceFrom(WorkspaceDraft source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Container = source.Container;
        Title = source.Title;
        Description = source.Description;
        WorkflowMode = source.WorkflowMode;
        AuthoringFormat = source.AuthoringFormat;
        WorkingDirectory = source.WorkingDirectory;
        SourceText = source.SourceText;
        UseMelomgForPdfs = source.UseMelomgForPdfs;
        AllowPlaceholdersOnFinalize = source.AllowPlaceholdersOnFinalize;
        AgentsMdExists = source.AgentsMdExists;

        _attachments.Clear();
        _attachments.AddRange(source._attachments);

        _copiedFolders.Clear();
        _copiedFolders.AddRange(source._copiedFolders);

        _components.Clear();
        _components.AddRange(source._components);

        return new DraftMutationOutcome("replace", "Replaced workspace draft.", null, null, ToSnapshot());
    }

    public Result<DraftMutationOutcome> RenameComponent(string componentId, string newTitle)
    {
        var idx = FindComponentIndex(componentId);
        if (idx < 0) return DraftErrors.ComponentNotFound(componentId);
        if (string.IsNullOrWhiteSpace(newTitle))
            return DraftErrors.InvalidDraft("Component title cannot be empty.");

        var trimmed = newTitle.Trim();
        var oldTitle = _components[idx].Title;
        _components[idx] = _components[idx] with { Title = trimmed };

        return new DraftMutationOutcome(
            "rename-comp",
            $"Renamed component from '{oldTitle}' to '{trimmed}'.",
            _components[idx].Id,
            null,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> AddComponent(BlueprintComponentKind kind, string? title)
    {
        var id = GenerateUniqueComponentId(kind);
        var defaultTitle = kind == BlueprintComponentKind.Quiz
            ? $"Quiz {_components.Count(c => c.Kind == BlueprintComponentKind.Quiz) + 1}"
            : $"Article {_components.Count(c => c.Kind == BlueprintComponentKind.Article) + 1}";
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? defaultTitle : title.Trim();

        var comp = new BlueprintComponent(id, kind, resolvedTitle, [], []);
        _components.Add(comp);

        var kindLabel = kind == BlueprintComponentKind.Quiz ? "quiz" : "article";
        return new DraftMutationOutcome(
            "add-comp",
            $"Added {kindLabel} component '{resolvedTitle}'.",
            comp.Id,
            null,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> RemoveComponent(string componentId)
    {
        var idx = FindComponentIndex(componentId);
        if (idx < 0) return DraftErrors.ComponentNotFound(componentId);

        var removed = _components[idx];
        _components.RemoveAt(idx);

        return new DraftMutationOutcome(
            "rm-comp",
            $"Removed component '{removed.Title}'.",
            removed.Id,
            null,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> MoveComponent(string componentId, int targetIndex)
    {
        var idx = FindComponentIndex(componentId);
        if (idx < 0) return DraftErrors.ComponentNotFound(componentId);
        if (targetIndex < 0 || targetIndex >= _components.Count)
            return DraftErrors.InvalidIndex(targetIndex, _components.Count);

        var comp = _components[idx];
        if (idx != targetIndex)
        {
            _components.RemoveAt(idx);
            _components.Insert(targetIndex, comp);
        }

        return new DraftMutationOutcome(
            "move-comp",
            $"Moved component '{comp.Title}' to position {targetIndex + 1}.",
            comp.Id,
            null,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> AddSpec(
        string componentId,
        string topic,
        int quantity,
        string? subtype,
        IReadOnlyList<string>? modes,
        string? notes,
        BlueprintContentSource? content)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var normalizedTopic = (topic ?? string.Empty).Trim().ToLowerInvariant();
        if (!IsValidTopicForKind(normalizedTopic, comp.Kind))
            return DraftErrors.InvalidTopic(topic ?? string.Empty, comp.Kind);

        if (quantity is < 1 or > 50)
            return DraftErrors.InvalidDraft($"Quantity {quantity} is out of range. Expected 1..50.");

        var items = GetMutableOrderedItems(comp);
        var cleanSubtype = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
        var cleanModes = modes?.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();

        string? firstAddedId = null;
        for (int i = 0; i < quantity; i++)
        {
            var effectiveSubtype = cleanSubtype;
            if (effectiveSubtype is null && cleanModes is { Count: > 0 })
                effectiveSubtype = cleanModes[i % cleanModes.Count];

            var newId = GenerateUniqueSpecId(items, normalizedTopic);
            firstAddedId ??= newId;
            items.Add(new BlueprintSpecInstance(
                newId,
                normalizedTopic,
                InstanceNumber: 1,
                Subtype: effectiveSubtype,
                Content: content));
        }

        var notesMap = ExtractNotesByTopic(comp);
        if (!string.IsNullOrWhiteSpace(notes))
            notesMap[normalizedTopic] = notes.Trim();

        var modesMap = ExtractModesByTopic(comp);
        if (cleanModes is { Count: > 0 })
            modesMap[normalizedTopic] = cleanModes;

        _components[compIdx] = RebuildComponent(comp, items, notesMap, modesMap);

        var summary = quantity == 1
            ? $"Added 1 '{normalizedTopic}' item to '{comp.Title}'."
            : $"Added {quantity} '{normalizedTopic}' items to '{comp.Title}'.";

        return new DraftMutationOutcome("add-spec", summary, comp.Id, firstAddedId, ToSnapshot());
    }

    public Result<DraftMutationOutcome> UpdateSpec(
        string componentId,
        string specId,
        string? subtype,
        bool hasSubtype,
        string? notes,
        bool hasNotes,
        IReadOnlyList<string>? modes,
        bool hasModes)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var items = GetMutableOrderedItems(comp);
        var specIdx = FindSpecIndex(items, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(componentId, specId);

        var target = items[specIdx];
        if (hasSubtype)
        {
            var cleanSub = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
            target = target with { Subtype = cleanSub };
            items[specIdx] = target;
        }

        var notesMap = ExtractNotesByTopic(comp);
        if (hasNotes)
        {
            if (string.IsNullOrWhiteSpace(notes))
                notesMap.Remove(target.Topic);
            else
                notesMap[target.Topic] = notes.Trim();
        }

        var modesMap = ExtractModesByTopic(comp);
        if (hasModes)
        {
            var cleanModes = (modes ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
            if (cleanModes.Count == 0)
                modesMap.Remove(target.Topic);
            else
                modesMap[target.Topic] = cleanModes;
        }
        else if (hasSubtype)
        {
            modesMap.Remove(target.Topic);
        }

        _components[compIdx] = RebuildComponent(comp, items, notesMap, modesMap);

        return new DraftMutationOutcome(
            "update-spec",
            $"Updated '{target.Topic}' item in '{comp.Title}'.",
            comp.Id,
            target.Id,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> RemoveSpec(string componentId, string specId)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var items = GetMutableOrderedItems(comp);
        var specIdx = FindSpecIndex(items, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(componentId, specId);

        var removed = items[specIdx];
        items.RemoveAt(specIdx);

        _components[compIdx] = RebuildComponent(comp, items, ExtractNotesByTopic(comp), ExtractModesByTopic(comp));

        return new DraftMutationOutcome(
            "rm-spec",
            $"Removed '{removed.Topic}' item from '{comp.Title}'.",
            comp.Id,
            removed.Id,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> MoveSpec(string componentId, string specId, int targetIndex)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var items = GetMutableOrderedItems(comp);
        var specIdx = FindSpecIndex(items, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(componentId, specId);
        if (targetIndex < 0 || targetIndex >= items.Count)
            return DraftErrors.InvalidIndex(targetIndex, items.Count);

        var item = items[specIdx];
        if (specIdx != targetIndex)
        {
            items.RemoveAt(specIdx);
            items.Insert(targetIndex, item);
        }

        _components[compIdx] = RebuildComponent(comp, items, ExtractNotesByTopic(comp), ExtractModesByTopic(comp));

        return new DraftMutationOutcome(
            "move-spec",
            $"Moved '{item.Topic}' item to position {targetIndex + 1} in '{comp.Title}'.",
            comp.Id,
            item.Id,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> CloneSpec(string componentId, string specId)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var items = GetMutableOrderedItems(comp);
        var specIdx = FindSpecIndex(items, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(componentId, specId);

        var source = items[specIdx];
        var newId = GenerateUniqueSpecId(items, source.Topic);
        var clone = source with
        {
            Id = newId,
            Content = source.Content is null ? null : source.Content with { }
        };
        items.Insert(specIdx + 1, clone);

        _components[compIdx] = RebuildComponent(comp, items, ExtractNotesByTopic(comp), ExtractModesByTopic(comp));

        return new DraftMutationOutcome(
            "clone-spec",
            $"Duplicated '{source.Topic}' item in '{comp.Title}'.",
            comp.Id,
            clone.Id,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> MoveSpecTo(
        string sourceComponentId,
        string specId,
        string targetComponentId,
        int? targetIndex)
    {
        var srcIdx = FindComponentIndex(sourceComponentId);
        if (srcIdx < 0) return DraftErrors.ComponentNotFound(sourceComponentId);

        var dstIdx = FindComponentIndex(targetComponentId);
        if (dstIdx < 0) return DraftErrors.ComponentNotFound(targetComponentId);

        var srcComp = _components[srcIdx];
        var dstComp = _components[dstIdx];

        if (srcComp.Kind != dstComp.Kind)
            return DraftErrors.ComponentKindMismatch(srcComp.Id, srcComp.Kind, dstComp.Id, dstComp.Kind);

        if (srcIdx == dstIdx)
        {
            var sameItems = GetMutableOrderedItems(srcComp);
            var idx = targetIndex ?? Math.Max(0, sameItems.Count - 1);
            return MoveSpec(sourceComponentId, specId, idx);
        }

        var srcItems = GetMutableOrderedItems(srcComp);
        var specIdx = FindSpecIndex(srcItems, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(sourceComponentId, specId);

        var dstItems = GetMutableOrderedItems(dstComp);
        int insertAt = targetIndex ?? dstItems.Count;
        if (insertAt < 0 || insertAt > dstItems.Count)
            return DraftErrors.InvalidIndex(insertAt, dstItems.Count + 1);

        var moved = srcItems[specIdx];
        srcItems.RemoveAt(specIdx);

        var newId = dstItems.Any(i => string.Equals(i.Id, moved.Id, StringComparison.OrdinalIgnoreCase))
            ? GenerateUniqueSpecId(dstItems, moved.Topic)
            : moved.Id;
        var movedCopy = moved with { Id = newId };
        dstItems.Insert(insertAt, movedCopy);

        _components[srcIdx] = RebuildComponent(srcComp, srcItems, ExtractNotesByTopic(srcComp), ExtractModesByTopic(srcComp));
        _components[dstIdx] = RebuildComponent(dstComp, dstItems, ExtractNotesByTopic(dstComp), ExtractModesByTopic(dstComp));

        return new DraftMutationOutcome(
            "move-spec-to",
            $"Moved '{moved.Topic}' item from '{srcComp.Title}' to '{dstComp.Title}'.",
            dstComp.Id,
            movedCopy.Id,
            ToSnapshot());
    }

    public Result<DraftMutationOutcome> SetSpecContent(string componentId, string specId, BlueprintContentSource content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var items = GetMutableOrderedItems(comp);
        var specIdx = FindSpecIndex(items, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(componentId, specId);

        var item = items[specIdx];
        items[specIdx] = item with { Content = content };

        _components[compIdx] = RebuildComponent(comp, items, ExtractNotesByTopic(comp), ExtractModesByTopic(comp));

        var actionText = content.Mode == BlueprintContentMode.None
            ? $"Cleared content for '{item.Topic}' item in '{comp.Title}'."
            : $"Updated content for '{item.Topic}' item in '{comp.Title}'.";

        return new DraftMutationOutcome("set-content", actionText, comp.Id, item.Id, ToSnapshot());
    }

    public Result<DraftMutationOutcome> ApplyComponentBlueprint(string targetComponentId, BlueprintComponent template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var compIdx = FindComponentIndex(targetComponentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(targetComponentId);

        var existing = _components[compIdx];
        if (existing.Kind != template.Kind)
            return PresetErrors.ComponentKindMismatch(existing.Id, existing.Kind, template.Kind);

        var normalizedTemplate = NormalizeComponent(template, compIdx + 1);
        var updated = normalizedTemplate with
        {
            Id = existing.Id,
            Title = string.IsNullOrWhiteSpace(normalizedTemplate.Title) ? existing.Title : normalizedTemplate.Title
        };
        _components[compIdx] = updated;

        return new DraftMutationOutcome(
            "apply-comp-preset",
            $"Applied component preset to '{updated.Title}'.",
            updated.Id,
            null,
            ToSnapshot());
    }

    public static bool IsValidTopicForKind(string topic, BlueprintComponentKind kind)
    {
        if (string.IsNullOrWhiteSpace(topic)) return false;
        return kind == BlueprintComponentKind.Article
            ? ArticleTopics.Contains(topic.Trim())
            : QuizTopics.Contains(topic.Trim());
    }

    private int FindComponentIndex(string componentId) =>
        _components.FindIndex(c => string.Equals(c.Id, componentId?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static int FindSpecIndex(List<BlueprintSpecInstance> items, string specId) =>
        items.FindIndex(i => string.Equals(i.Id, specId?.Trim(), StringComparison.OrdinalIgnoreCase));

    private string GenerateUniqueComponentId(BlueprintComponentKind kind)
    {
        var prefix = kind == BlueprintComponentKind.Quiz ? "q" : "a";
        int n = 1;
        while (_components.Any(c => string.Equals(c.Id, $"{prefix}{n}", StringComparison.OrdinalIgnoreCase)))
            n++;
        return $"{prefix}{n}";
    }

    private static string GenerateUniqueSpecId(IEnumerable<BlueprintSpecInstance> existing, string topic)
    {
        var used = existing.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 1;
        while (used.Contains($"{topic}_{n}"))
            n++;
        return $"{topic}_{n}";
    }

    private static List<BlueprintSpecInstance> GetMutableOrderedItems(BlueprintComponent comp) =>
        comp.OrderedItems is { Count: > 0 }
            ? comp.OrderedItems.ToList()
            : SpecOrderExpander.Expand(comp).ToList();

    private static Dictionary<string, string> ExtractNotesByTopic(BlueprintComponent comp)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sel in comp.Selections)
        {
            if (!string.IsNullOrWhiteSpace(sel.Topic) && !string.IsNullOrWhiteSpace(sel.Notes))
                map[sel.Topic.Trim().ToLowerInvariant()] = sel.Notes.Trim();
        }
        return map;
    }

    private static Dictionary<string, IReadOnlyList<string>> ExtractModesByTopic(BlueprintComponent comp)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sel in comp.Selections)
        {
            if (!string.IsNullOrWhiteSpace(sel.Topic) && sel.Modes is { Count: > 0 })
                map[sel.Topic.Trim().ToLowerInvariant()] = sel.Modes.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
        }
        return map;
    }

    private static BlueprintComponent NormalizeComponent(BlueprintComponent comp, int fallbackNumber = 1)
    {
        var id = string.IsNullOrWhiteSpace(comp.Id)
            ? $"{(comp.Kind == BlueprintComponentKind.Quiz ? "q" : "a")}{fallbackNumber}"
            : comp.Id.Trim();
        var title = string.IsNullOrWhiteSpace(comp.Title)
            ? (comp.Kind == BlueprintComponentKind.Quiz ? $"Quiz {fallbackNumber}" : $"Article {fallbackNumber}")
            : comp.Title.Trim();

        var selections = comp.Selections ?? [];
        var normalized = comp with { Id = id, Title = title, Selections = selections };
        var items = normalized.OrderedItems is { Count: > 0 }
            ? normalized.OrderedItems.ToList()
            : SpecOrderExpander.Expand(normalized).ToList();

        return RebuildComponent(normalized, items, ExtractNotesByTopic(normalized), ExtractModesByTopic(normalized));
    }

    private static BlueprintComponent RebuildComponent(
        BlueprintComponent comp,
        List<BlueprintSpecInstance> items,
        Dictionary<string, string> notesByTopic,
        Dictionary<string, IReadOnlyList<string>> modesByTopic)
    {
        var renumbered = new List<BlueprintSpecInstance>(items.Count);
        var perTopicCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var topicOrder = new List<string>();
        var subtypeCountsByTopic = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var inst in items)
        {
            var topic = inst.Topic.Trim().ToLowerInvariant();
            int nextNum = perTopicCounters.GetValueOrDefault(topic, 0) + 1;
            perTopicCounters[topic] = nextNum;
            if (nextNum == 1) topicOrder.Add(topic);

            var cleanId = string.IsNullOrWhiteSpace(inst.Id) ? $"{topic}_{nextNum}" : inst.Id.Trim();
            if (!usedIds.Add(cleanId))
            {
                int suffix = nextNum;
                while (!usedIds.Add($"{topic}_{suffix}"))
                    suffix++;
                cleanId = $"{topic}_{suffix}";
            }

            var cleanSubtype = string.IsNullOrWhiteSpace(inst.Subtype) ? null : inst.Subtype.Trim();
            if (cleanSubtype is not null)
            {
                if (!subtypeCountsByTopic.TryGetValue(topic, out var subMap))
                {
                    subMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    subtypeCountsByTopic[topic] = subMap;
                }
                subMap[cleanSubtype] = subMap.GetValueOrDefault(cleanSubtype, 0) + 1;
            }

            renumbered.Add(inst with
            {
                Id = cleanId,
                Topic = topic,
                InstanceNumber = nextNum,
                Subtype = cleanSubtype
            });
        }

        var selections = new List<BlueprintSelection>(topicOrder.Count);
        foreach (var topic in topicOrder)
        {
            notesByTopic.TryGetValue(topic, out var notes);
            modesByTopic.TryGetValue(topic, out var modes);
            subtypeCountsByTopic.TryGetValue(topic, out var modeCounts);

            IReadOnlyList<string>? effectiveModes = modes is { Count: > 0 }
                ? modes
                : (modeCounts is { Count: > 0 } ? modeCounts.Keys.ToList() : null);

            selections.Add(new BlueprintSelection(
                Topic: topic,
                Enabled: true,
                DesiredCount: perTopicCounters[topic],
                Notes: notes,
                Modes: effectiveModes,
                ModeCounts: modeCounts is { Count: > 0 } ? modeCounts : null));
        }

        return comp with
        {
            Selections = selections,
            OrderedItems = renumbered
        };
    }

    private static IReadOnlyList<BlueprintComponent> BuildComponentsFromLegacySelections(
        BlueprintContainerKind container,
        string fallbackTitle,
        IReadOnlyList<BlueprintSelection>? selections)
    {
        if (selections is not { Count: > 0 })
            return [];

        bool isQuiz = container == BlueprintContainerKind.StandaloneQuiz;
        return
        [
            new BlueprintComponent(
                isQuiz ? "q1" : "a1",
                isQuiz ? BlueprintComponentKind.Quiz : BlueprintComponentKind.Article,
                fallbackTitle,
                selections)
        ];
    }

    private static string FormatContainerLabel(BlueprintContainerKind kind) => kind switch
    {
        BlueprintContainerKind.StandaloneArticle => "Standalone Article",
        BlueprintContainerKind.StandaloneQuiz => "Standalone Quiz",
        _ => "Study Session"
    };

    private static string FormatAuthoringLabel(DraftAuthoringFormat fmt) => fmt switch
    {
        DraftAuthoringFormat.SingleMarkdown => "Single Markdown",
        DraftAuthoringFormat.Json => "JSON",
        _ => "Modular Markdown Directory"
    };

    private static string FormatWorkflowLabel(DraftWorkflowMode mode) => mode switch
    {
        DraftWorkflowMode.LiveAgent => "Live Agent",
        DraftWorkflowMode.ClassicPrompt => "Classic Prompt",
        _ => "Direct Build"
    };
}
