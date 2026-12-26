using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Drafting.Drafts;

public sealed class WorkspaceDraft
{
    public const string DefaultTitle = "Untitled Study Session";

    public static IReadOnlySet<string> ArticleTopics => ContentTopicCatalog.ArticleTopicSet;

    public static IReadOnlySet<string> QuizTopics => ContentTopicCatalog.QuizTopicSet;

    private readonly List<BlueprintComponent> _components;
    private readonly List<DraftSourceAttachment> _attachments;
    private readonly List<string> _copiedFolders;

    private WorkspaceDraft(
        string title,
        string? description,
        DraftWorkflowMode workflowMode,
        string? workingDirectory,
        string? sourceText,
        IEnumerable<DraftSourceAttachment> attachments,
        IEnumerable<string> copiedFolders,
        IEnumerable<BlueprintComponent> components,
        bool usePdfExtraction,
        bool allowPlaceholdersOnFinalize,
        bool agentsMdExists,
        string? publishedSessionId = null,
        string? subject = null,
        string? topic = null)
    {
        Title = title;
        Description = description;
        Subject = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
        Topic = string.IsNullOrWhiteSpace(topic) ? null : topic.Trim();
        WorkflowMode = workflowMode;
        WorkingDirectory = workingDirectory;
        SourceText = sourceText;
        _attachments = attachments.ToList();
        _copiedFolders = copiedFolders.ToList();
        _components = components.ToList();
        UsePdfExtraction = usePdfExtraction;
        AllowPlaceholdersOnFinalize = allowPlaceholdersOnFinalize;
        AgentsMdExists = agentsMdExists;
        PublishedSessionId = string.IsNullOrWhiteSpace(publishedSessionId) ? null : publishedSessionId.Trim();
    }

    public string Title { get; private set; }
    public string? Description { get; private set; }
    public string? Subject { get; private set; }
    public string? Topic { get; private set; }
    public DraftWorkflowMode WorkflowMode { get; private set; }
    public string? WorkingDirectory { get; private set; }
    public string? SourceText { get; private set; }
    public IReadOnlyList<DraftSourceAttachment> Attachments => _attachments;
    public IReadOnlyList<string> CopiedFolders => _copiedFolders;
    public IReadOnlyList<BlueprintComponent> Components => _components;
    public bool UsePdfExtraction { get; private set; }
    public bool AllowPlaceholdersOnFinalize { get; private set; }
    public bool AgentsMdExists { get; private set; }
    public string? PublishedSessionId { get; private set; }

    public void BindPublishedSession(string? sessionId)
    {
        PublishedSessionId = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim();
    }

    public static WorkspaceDraft CreateDefault(string? workingDirectory = null) =>
        new(
            title: DefaultTitle,
            description: null,
            workflowMode: DraftWorkflowMode.Direct,
            workingDirectory: string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory.Trim(),
            sourceText: null,
            attachments: [],
            copiedFolders: [],
            components: [],
            usePdfExtraction: false,
            allowPlaceholdersOnFinalize: false,
            agentsMdExists: false);

    public static WorkspaceDraft Rehydrate(WorkspaceDraftSnapshot snapshot, string? workingDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var title = string.IsNullOrWhiteSpace(snapshot.Title) ? DefaultTitle : snapshot.Title.Trim();
        var description = string.IsNullOrWhiteSpace(snapshot.Description) ? null : snapshot.Description.Trim();
        var rawComponents = snapshot.Components ?? [];

        var normalizedComponents = rawComponents
            .Select((c, idx) => NormalizeComponent(c, idx + 1))
            .ToList();

        var workDir = !string.IsNullOrWhiteSpace(workingDirectoryOverride)
            ? workingDirectoryOverride.Trim()
            : (string.IsNullOrWhiteSpace(snapshot.WorkingDirectory) ? null : snapshot.WorkingDirectory.Trim());

        return new WorkspaceDraft(
            title: title,
            description: description,
            workflowMode: snapshot.WorkflowMode,
            workingDirectory: workDir,
            sourceText: snapshot.SourceText,
            attachments: snapshot.Attachments ?? [],
            copiedFolders: snapshot.CopiedFolders ?? [],
            components: normalizedComponents,
            usePdfExtraction: snapshot.UsePdfExtraction,
            allowPlaceholdersOnFinalize: snapshot.AllowPlaceholdersOnFinalize,
            agentsMdExists: snapshot.AgentsMdExists,
            publishedSessionId: snapshot.PublishedSessionId,
            subject: snapshot.Subject,
            topic: snapshot.Topic);
    }

    public WorkspaceDraftSnapshot ToSnapshot(bool? agentsMdExistsOverride = null) =>
        new(
            Title: Title,
            Description: Description,
            WorkflowMode: WorkflowMode,
            WorkingDirectory: WorkingDirectory,
            SourceText: SourceText,
            Attachments: _attachments.ToList(),
            CopiedFolders: _copiedFolders.ToList(),
            Components: _components.ToList(),
            UsePdfExtraction: UsePdfExtraction,
            AllowPlaceholdersOnFinalize: AllowPlaceholdersOnFinalize,
            AgentsMdExists: agentsMdExistsOverride ?? AgentsMdExists,
            PublishedSessionId: PublishedSessionId,
            Subject: Subject,
            Topic: Topic);

    public NormalizedBlueprint ToBlueprint(bool? allowPlaceholdersOverride = null) =>
        new(
            Title: Title,
            Description: Description,
            Components: _components.ToList(),
            AllowPlaceholders: allowPlaceholdersOverride ?? AllowPlaceholdersOnFinalize,
            Subject: Subject,
            Topic: Topic);

    public DraftReadinessReport EvaluateReadiness() =>
        DraftReadinessEvaluator.Evaluate(_components);

    public static bool IsSpecFilled(BlueprintSpecInstance inst) =>
        DraftReadinessEvaluator.IsSpecFilled(inst);

    public static (bool IsFilled, string? Reason) EvaluateSpecContentReadiness(BlueprintSpecInstance inst) =>
        DraftReadinessEvaluator.EvaluateSpecContent(inst);

    public static bool IsValidTopicForKind(string topic, BlueprintComponentKind kind) => kind switch
    {
        BlueprintComponentKind.Article => ContentTopicCatalog.IsArticleTopic(topic),
        BlueprintComponentKind.Quiz => ContentTopicCatalog.IsQuizTopic(topic),
        BlueprintComponentKind.CaseStudy => ContentTopicCatalog.IsArticleTopic(topic) || ContentTopicCatalog.IsQuizTopic(topic),
        _ => false
    };

    public Result<DraftMutationOutcome> PatchMetadata(
        string? title,
        bool hasTitle,
        string? description,
        bool hasDescription,
        DraftWorkflowMode? workflowMode,
        bool? usePdfExtraction,
        bool? allowPlaceholdersOnFinalize,
        string? sourceText,
        bool hasSourceText,
        string? subject = null,
        bool hasSubject = false,
        string? topic = null,
        bool hasTopic = false)
    {
        var changed = new List<string>();

        if (hasTitle)
        {
            var titleRes = SessionTitleValidator.ValidateOptional(title, DefaultTitle);
            if (!titleRes.IsSuccess) return titleRes.Error!;
            Title = titleRes.Value;
            changed.Add("title");
        }

        if (hasDescription)
        {
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            changed.Add("description");
        }

        if (hasSubject)
        {
            var subjRes = TaxonomyNameValidator.ValidateRequired(subject, "subject");
            if (!subjRes.IsSuccess) return subjRes.Error!;
            Subject = subjRes.Value;
            changed.Add("subject");
        }

        if (hasTopic)
        {
            var topicRes = TaxonomyNameValidator.ValidateRequired(topic, "topic");
            if (!topicRes.IsSuccess) return topicRes.Error!;
            Topic = topicRes.Value;
            changed.Add("topic");
        }

        if (workflowMode.HasValue)
        {
            WorkflowMode = workflowMode.Value;
            var label = workflowMode.Value == DraftWorkflowMode.LiveAgent ? "Live Agent" : "Direct Build";
            changed.Add($"workflow mode ({label})");
        }

        if (usePdfExtraction.HasValue)
        {
            UsePdfExtraction = usePdfExtraction.Value;
            changed.Add(usePdfExtraction.Value ? "enabled PDF figure extraction" : "disabled PDF figure extraction");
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

        Title = source.Title;
        Description = source.Description;
        Subject = source.Subject;
        Topic = source.Topic;
        WorkflowMode = source.WorkflowMode;
        WorkingDirectory = source.WorkingDirectory;
        SourceText = source.SourceText;
        UsePdfExtraction = source.UsePdfExtraction;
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
        var defaultTitle = kind switch
        {
            BlueprintComponentKind.Quiz => $"Quiz {_components.Count(c => c.Kind == BlueprintComponentKind.Quiz) + 1}",
            BlueprintComponentKind.CaseStudy => $"Case Study {_components.Count(c => c.Kind == BlueprintComponentKind.CaseStudy) + 1}",
            _ => $"Article {_components.Count(c => c.Kind == BlueprintComponentKind.Article) + 1}"
        };
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? defaultTitle : title.Trim();

        var comp = new BlueprintComponent(id, kind, resolvedTitle, []);
        _components.Add(comp);

        var kindLabel = kind switch
        {
            BlueprintComponentKind.Quiz => "quiz",
            BlueprintComponentKind.CaseStudy => "case-study",
            _ => "article"
        };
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
        BlueprintContentSource? content,
        string? specId = null)
    {
        var compIdx = FindComponentIndex(componentId);
        if (compIdx < 0) return DraftErrors.ComponentNotFound(componentId);

        var comp = _components[compIdx];
        var normalizedTopic = (topic ?? string.Empty).Trim().ToLowerInvariant();
        if (!IsValidTopicForKind(normalizedTopic, comp.Kind))
            return DraftErrors.InvalidTopic(topic ?? string.Empty, comp.Kind, comp.Id, comp.Title);

        if (quantity is < 1 or > 50)
            return DraftErrors.InvalidDraft($"Quantity {quantity} is out of range. Expected 1..50.");

        var items = GetMutableOrderedItems(comp);
        string? explicitSpecId = null;
        if (!string.IsNullOrWhiteSpace(specId))
        {
            if (quantity > 1)
                return DraftErrors.InvalidDraft("Explicit specId can only be used when quantity is 1.");

            var refRes = RefKeyValidator.ValidateAndNormalize(specId);
            if (!refRes.IsSuccess) return refRes.Error!;
            explicitSpecId = refRes.Value;

            if (items.Any(x => string.Equals(x.Id, explicitSpecId, StringComparison.OrdinalIgnoreCase)))
                return DraftErrors.InvalidDraft($"Duplicate specId '{explicitSpecId}' in component '{comp.Id}'.");
        }

        var cleanSubtype = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
        var cleanModes = modes?.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

        if (cleanSubtype is not null && cleanModes is { Count: > 0 } &&
            (cleanModes.Count > 1 || !string.Equals(cleanModes[0], cleanSubtype, StringComparison.OrdinalIgnoreCase)))
            return DraftErrors.InvalidInput("Cannot specify conflicting '--subtype' and '--modes' together.");

        string? firstAddedId = null;
        for (int i = 0; i < quantity; i++)
        {
            var effectiveSubtype = cleanSubtype;
            if (effectiveSubtype is null && cleanModes is { Count: > 0 })
            {
                effectiveSubtype = quantity == 1
                    ? string.Join(" ", cleanModes)
                    : cleanModes[i % cleanModes.Count];
            }

            var newId = explicitSpecId ?? GenerateUniqueSpecId(items, normalizedTopic);
            firstAddedId ??= newId;
            items.Add(new BlueprintSpecInstance(
                newId,
                normalizedTopic,
                InstanceNumber: 1,
                Subtype: effectiveSubtype,
                Content: content,
                Notes: cleanNotes));
        }

        _components[compIdx] = RebuildComponent(comp, items);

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
        if (hasSubtype && hasModes &&
            !string.IsNullOrWhiteSpace(subtype) &&
            modes is { Count: > 0 } && modes.Any(m => !string.IsNullOrWhiteSpace(m)))
        {
            return DraftErrors.InvalidInput("Cannot specify both '--subtype' and '--modes' together.");
        }

        if (hasSubtype)
        {
            var cleanSub = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
            target = target with { Subtype = cleanSub };
        }
        else if (hasModes)
        {
            var cleanModes = (modes ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
            target = target with { Subtype = cleanModes.Count == 0 ? null : string.Join(" ", cleanModes) };
        }

        if (hasNotes)
        {
            target = target with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim() };
        }

        items[specIdx] = target;
        _components[compIdx] = RebuildComponent(comp, items);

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

        _components[compIdx] = RebuildComponent(comp, items);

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

        _components[compIdx] = RebuildComponent(comp, items);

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

        _components[compIdx] = RebuildComponent(comp, items);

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

        var srcItems = GetMutableOrderedItems(srcComp);
        var specIdx = FindSpecIndex(srcItems, specId);
        if (specIdx < 0) return DraftErrors.SpecNotFound(sourceComponentId, specId);

        if (!IsValidTopicForKind(srcItems[specIdx].Topic, dstComp.Kind))
            return DraftErrors.ComponentKindMismatch(srcComp.Id, srcComp.Kind, dstComp.Id, dstComp.Kind);

        if (srcIdx == dstIdx)
        {
            var idx = targetIndex ?? Math.Max(0, srcItems.Count - 1);
            return MoveSpec(sourceComponentId, specId, idx);
        }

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

        _components[srcIdx] = RebuildComponent(srcComp, srcItems);
        _components[dstIdx] = RebuildComponent(dstComp, dstItems);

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

        _components[compIdx] = RebuildComponent(comp, items);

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
        var usedElsewhere = CollectUsedIdsExcludingComponent(compIdx);
        var remappedItems = new List<BlueprintSpecInstance>((normalizedTemplate.OrderedItems ?? []).Count);
        foreach (var item in normalizedTemplate.OrderedItems ?? [])
        {
            var nextId = item.Id;
            if (!usedElsewhere.Add(nextId))
            {
                int n = 1;
                while (!usedElsewhere.Add($"{item.Topic}_{n}"))
                    n++;
                nextId = $"{item.Topic}_{n}";
            }
            remappedItems.Add(nextId == item.Id ? item : item with { Id = nextId });
        }
        var updated = RebuildComponent(
            normalizedTemplate with
            {
                Id = existing.Id,
                Title = string.IsNullOrWhiteSpace(template.Title) ? existing.Title : normalizedTemplate.Title
            },
            remappedItems);
        _components[compIdx] = updated;

        return new DraftMutationOutcome(
            "apply-comp-preset",
            $"Applied component preset to '{updated.Title}'.",
            updated.Id,
            null,
            ToSnapshot());
    }

    private int FindComponentIndex(string componentId) =>
        _components.FindIndex(c => string.Equals(c.Id, componentId?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static int FindSpecIndex(List<BlueprintSpecInstance> items, string specId) =>
        items.FindIndex(i => string.Equals(i.Id, specId?.Trim(), StringComparison.OrdinalIgnoreCase));

    private string GenerateUniqueComponentId(BlueprintComponentKind kind)
    {
        var prefix = kind switch
        {
            BlueprintComponentKind.Quiz => "quiz_",
            BlueprintComponentKind.CaseStudy => "case_",
            _ => "a"
        };
        int n = 1;
        while (_components.Any(c => string.Equals(c.Id, $"{prefix}{n}", StringComparison.OrdinalIgnoreCase)))
            n++;
        return $"{prefix}{n}";
    }

    private HashSet<string> CollectUsedIdsExcludingComponent(int excludedIndex = -1)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _components.Count; i++)
        {
            if (i == excludedIndex) continue;
            var c = _components[i];
            if (!string.IsNullOrWhiteSpace(c.Id)) used.Add(c.Id);
            foreach (var item in c.OrderedItems ?? [])
                if (!string.IsNullOrWhiteSpace(item.Id)) used.Add(item.Id);
        }
        return used;
    }

    private string GenerateUniqueSpecId(IEnumerable<BlueprintSpecInstance> existing, string topic)
    {
        var used = CollectUsedIdsExcludingComponent();
        foreach (var item in existing)
            if (!string.IsNullOrWhiteSpace(item.Id)) used.Add(item.Id);
        int n = 1;
        while (used.Contains($"{topic}_{n}"))
            n++;
        return $"{topic}_{n}";
    }

    private static List<BlueprintSpecInstance> GetMutableOrderedItems(BlueprintComponent comp) =>
        (comp.OrderedItems ?? []).ToList();

    private static BlueprintComponent NormalizeComponent(BlueprintComponent comp, int fallbackNumber = 1)
    {
        var prefix = comp.Kind switch
        {
            BlueprintComponentKind.Quiz => "quiz_",
            BlueprintComponentKind.CaseStudy => "case_",
            _ => "a"
        };
        var defaultTitle = comp.Kind switch
        {
            BlueprintComponentKind.Quiz => $"Quiz {fallbackNumber}",
            BlueprintComponentKind.CaseStudy => $"Case Study {fallbackNumber}",
            _ => $"Article {fallbackNumber}"
        };
        var id = string.IsNullOrWhiteSpace(comp.Id)
            ? $"{prefix}{fallbackNumber}"
            : comp.Id.Trim();
        var title = string.IsNullOrWhiteSpace(comp.Title)
            ? defaultTitle
            : comp.Title.Trim();

        var normalized = comp with { Id = id, Title = title };
        var items = (normalized.OrderedItems ?? []).ToList();
        return RebuildComponent(normalized, items);
    }

    private static BlueprintComponent RebuildComponent(
        BlueprintComponent comp,
        List<BlueprintSpecInstance> items)
    {
        var renumbered = new List<BlueprintSpecInstance>(items.Count);
        var perTopicCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var inst in items)
        {
            var topic = inst.Topic.Trim().ToLowerInvariant();
            int nextNum = perTopicCounters.GetValueOrDefault(topic, 0) + 1;
            perTopicCounters[topic] = nextNum;

            var cleanId = string.IsNullOrWhiteSpace(inst.Id) ? $"{topic}_{nextNum}" : inst.Id.Trim();
            if (!usedIds.Add(cleanId))
            {
                int suffix = nextNum;
                while (!usedIds.Add($"{topic}_{suffix}"))
                    suffix++;
                cleanId = $"{topic}_{suffix}";
            }

            var cleanSubtype = string.IsNullOrWhiteSpace(inst.Subtype) ? null : inst.Subtype.Trim();
            var cleanNotes = string.IsNullOrWhiteSpace(inst.Notes) ? null : inst.Notes.Trim();

            renumbered.Add(inst with
            {
                Id = cleanId,
                Topic = topic,
                InstanceNumber = nextNum,
                Subtype = cleanSubtype,
                Notes = cleanNotes
            });
        }

        return comp with { OrderedItems = renumbered };
    }
}
