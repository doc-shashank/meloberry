using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.Workspaces;

public static class SessionEnumParser
{
    public static bool TryParseComponentKind(string? raw, out ComponentKind value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "article":
                value = ComponentKind.Article;
                return true;
            case "quiz":
                value = ComponentKind.Quiz;
                return true;
            case "casestudy":
            case "case-study":
            case "case_study":
                value = ComponentKind.CaseStudy;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<ComponentKind?> ParseOptionalComponentKind(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<ComponentKind?>.Success(null);

        return TryParseComponentKind(raw, out var value)
            ? Result<ComponentKind?>.Success(value)
            : SessionAuthoringErrors.InvalidEnumValue("componentKind", raw, "article, quiz, case-study");
    }

    public static bool TryParseContentMode(string? raw, out SpecContentMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "none":
                value = SpecContentMode.None;
                return true;
            case "data":
                value = SpecContentMode.Data;
                return true;
            case "bodyfile":
                value = SpecContentMode.BodyFile;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<SpecContentMode?> ParseOptionalContentMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<SpecContentMode?>.Success(null);

        return TryParseContentMode(raw, out var value)
            ? Result<SpecContentMode?>.Success(value)
            : SessionAuthoringErrors.InvalidEnumValue("contentMode", raw, "none, data, bodyFile");
    }

    public static bool TryParseWorkflowMode(string? raw, out SessionWorkflowMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim())
        {
            case "direct":
            case "Direct":
                value = SessionWorkflowMode.Direct;
                return true;
            case "liveAgent":
            case "LiveAgent":
                value = SessionWorkflowMode.LiveAgent;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<SessionWorkflowMode?> ParseOptionalWorkflowMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<SessionWorkflowMode?>.Success(null);

        return TryParseWorkflowMode(raw, out var value)
            ? Result<SessionWorkflowMode?>.Success(value)
            : SessionAuthoringErrors.InvalidEnumValue("workflowMode", raw, "direct, liveAgent");
    }
}

public abstract record SessionMutation
{
    private SessionMutation() { }

    public abstract string Op { get; }

    public sealed record PatchMeta(
        string? Title = null,
        bool HasTitle = false,
        string? Description = null,
        bool HasDescription = false,
        SessionWorkflowMode? WorkflowMode = null,
        bool? UsePdfExtraction = null,
        string? SourceText = null,
        bool HasSourceText = false,
        string? Subject = null,
        bool HasSubject = false,
        string? Topic = null,
        bool HasTopic = false) : SessionMutation
    {
        public override string Op => "patch-meta";
    }

    public sealed record AddComponent(
        ComponentKind Kind,
        string? Title = null) : SessionMutation
    {
        public override string Op => "add-comp";
    }

    public sealed record RenameComponent(
        string ComponentId,
        string Title) : SessionMutation
    {
        public override string Op => "rename-comp";
    }

    public sealed record RemoveComponent(string ComponentId) : SessionMutation
    {
        public override string Op => "rm-comp";
    }

    public sealed record MoveComponent(
        string ComponentId,
        int TargetIndex) : SessionMutation
    {
        public override string Op => "move-comp";
    }

    public sealed record AddSpec(
        string ComponentId,
        string Topic,
        int Quantity = 1,
        string? Subtype = null,
        IReadOnlyList<string>? Modes = null,
        string? Notes = null,
        SpecContentMode? ContentMode = null,
        JsonElement? Data = null,
        string? BodyFile = null,
        string? SpecId = null) : SessionMutation
    {
        public override string Op => "add-spec";
    }

    public sealed record UpdateSpec(
        string ComponentId,
        string SpecId,
        string? Subtype = null,
        bool HasSubtype = false,
        string? Notes = null,
        bool HasNotes = false,
        IReadOnlyList<string>? Modes = null,
        bool HasModes = false) : SessionMutation
    {
        public override string Op => "update-spec";
    }

    public sealed record RemoveSpec(
        string ComponentId,
        string SpecId) : SessionMutation
    {
        public override string Op => "rm-spec";
    }

    public sealed record MoveSpec(
        string ComponentId,
        string SpecId,
        int TargetIndex) : SessionMutation
    {
        public override string Op => "move-spec";
    }

    public sealed record CloneSpec(
        string ComponentId,
        string SpecId) : SessionMutation
    {
        public override string Op => "clone-spec";
    }

    public sealed record MoveSpecTo(
        string SourceComponentId,
        string SpecId,
        string TargetComponentId,
        int? TargetIndex = null) : SessionMutation
    {
        public override string Op => "move-spec-to";
    }

    public sealed record SetSpecContent(
        string ComponentId,
        string SpecId,
        SpecContentMode ContentMode,
        JsonElement? Data = null,
        string? BodyFile = null) : SessionMutation
    {
        public override string Op => "set-content";
    }
}

public sealed record GetSessionEditorQuery(
    string? SessionId = null,
    string? WorkspacePath = null);

public sealed record GetSessionEditorResponse(
    string SessionId,
    string WorkspacePath,
    SessionEditorSnapshot Session,
    SessionReadinessReport Readiness,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<DiagnosticWarning>? Warnings = null);

public sealed record MutateSessionAuthoringCommand(
    SessionMutation Mutation,
    string? SessionId = null,
    string? WorkspacePath = null);

public sealed record MutateSessionAuthoringResponse(
    string SessionId,
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    SessionEditorSnapshot Session,
    SessionReadinessReport Readiness);

public sealed record CheckSessionReadinessQuery(
    string? Target = null,
    string? SessionId = null,
    string? WorkspacePath = null,
    string? InlineSessionJson = null);

public static class SessionDocumentProjector
{
    public static SessionEditorSnapshot ProjectSnapshot(
        SessionDocumentContext doc,
        bool agentsMdExists = false)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var session = doc.Session;
        var pendingByComp = doc.PendingSpecs
            .GroupBy(p => p.ComponentId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.SortIndex).ToList(), StringComparer.OrdinalIgnoreCase);

        var editorComponents = new List<SessionEditorComponent>(session.Components.Count);
        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            var merged = BuildMergedOrderedItems(comp, pendingByComp.TryGetValue(comp.Id, out var pl) ? pl : []);
            var title = !string.IsNullOrWhiteSpace(comp.Title)
                ? comp.Title.Trim()
                : comp.Kind switch
                {
                    ComponentKind.Quiz => $"Quiz {comp.Index}",
                    ComponentKind.CaseStudy => $"Case Study {comp.Index}",
                    _ => $"Article {comp.Index}"
                };

            editorComponents.Add(new SessionEditorComponent(comp.Id, comp.Kind, title, merged));
        }

        return new SessionEditorSnapshot(
            SessionId: session.Id,
            Title: session.Name,
            Description: string.IsNullOrWhiteSpace(session.Description) ? null : session.Description,
            WorkflowMode: doc.StudioMeta.WorkflowMode,
            WorkingDirectory: doc.StorageDirectory,
            SourceText: doc.StudioMeta.SourceText,
            Components: editorComponents,
            UsePdfExtraction: doc.StudioMeta.UsePdfExtraction,
            AgentsMdExists: agentsMdExists,
            Subject: string.IsNullOrWhiteSpace(session.Subject) ? null : session.Subject,
            Topic: string.IsNullOrWhiteSpace(session.Topic) ? null : session.Topic,
            PendingSpecCount: doc.PendingSpecs.Count);
    }

    public static SessionReadinessReport EvaluateReadiness(
        SessionEditorSnapshot snapshot,
        LintReportResponse? lintReport = null)
    {
        var comps = snapshot.Components ?? [];
        var compReports = new List<SessionComponentReadiness>(comps.Count);
        int totalSpecs = 0;
        int filledSpecs = 0;
        int missingSpecs = 0;
        int invalidSpecs = 0;

        var lintErrorByTarget = new Dictionary<string, LintIssue>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<DiagnosticWarning>();
        if (lintReport?.Issues is { Count: > 0 })
        {
            foreach (var li in lintReport.Issues)
            {
                if (string.Equals(li.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new DiagnosticWarning(li.Code, li.Message, "Warning", TargetId: li.TargetId));
                }
                else if (!string.IsNullOrWhiteSpace(li.TargetId))
                {
                    lintErrorByTarget.TryAdd(li.TargetId, li);
                }
            }
        }

        foreach (var comp in comps)
        {
            var items = comp.OrderedItems ?? [];
            var specReports = new List<SessionSpecReadinessItem>(items.Count);
            int compFilled = 0;

            foreach (var item in items)
            {
                totalSpecs++;
                var mode = item.Content?.Mode ?? SpecContentMode.None;
                bool isFilled = mode switch
                {
                    SpecContentMode.BodyFile => !string.IsNullOrWhiteSpace(item.Content?.BodyFile),
                    SpecContentMode.Data => item.Content?.Data is { ValueKind: JsonValueKind.Object } obj && obj.EnumerateObject().Any(),
                    _ => false
                };

                bool isValid = item.IsValid;
                string? errCode = item.ValidationErrorCode;
                string? reason = item.ValidationError;

                if (isValid && lintErrorByTarget.TryGetValue(item.Id, out var lintErr))
                {
                    isValid = false;
                    errCode = lintErr.Code;
                    reason = lintErr.Message;
                }
                else if (isValid && string.Equals(item.Topic, "link", StringComparison.OrdinalIgnoreCase))
                {
                    var cardId = item.Content?.Data is { ValueKind: JsonValueKind.Object } d &&
                                 d.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : item.Id;
                    if (!string.IsNullOrWhiteSpace(cardId) && lintErrorByTarget.TryGetValue($"{comp.Id}:link:{cardId}", out var linkErr))
                    {
                        isValid = false;
                        errCode = linkErr.Code;
                        reason = linkErr.Message;
                    }
                }

                if (!isFilled)
                {
                    missingSpecs++;
                    reason ??= "No content authored yet.";
                }
                else
                {
                    filledSpecs++;
                    compFilled++;
                }

                if (!isValid)
                    invalidSpecs++;

                specReports.Add(new SessionSpecReadinessItem(
                    ComponentId: comp.Id,
                    ComponentTitle: comp.Title,
                    SpecId: item.Id,
                    Topic: item.Topic,
                    InstanceNumber: item.InstanceNumber,
                    Subtype: item.Subtype,
                    IsFilled: isFilled,
                    ContentMode: mode,
                    Reason: reason,
                    IsValid: isValid,
                    ValidationErrorCode: errCode));
            }

            bool compReady = items.Count > 0 && specReports.All(s => s.IsFilled && s.IsValid);
            if (comp.Kind == ComponentKind.CaseStudy && compReady)
            {
                bool hasVignette = items.Any(i => ContentTopicCatalog.IsArticleBlockTopic(i.Topic));
                bool hasQuestion = items.Any(i => ContentTopicCatalog.IsQuizTopic(i.Topic));
                if (!hasVignette || !hasQuestion)
                    compReady = false;
            }

            compReports.Add(new SessionComponentReadiness(
                ComponentId: comp.Id,
                Title: comp.Title,
                Kind: comp.Kind,
                TotalSpecs: items.Count,
                FilledSpecs: compFilled,
                IsReady: compReady,
                Specs: specReports));
        }

        bool sessionReady = comps.Count > 0 &&
                            missingSpecs == 0 &&
                            invalidSpecs == 0 &&
                            compReports.All(c => c.IsReady) &&
                            (lintReport is null || lintReport.ErrorCount == 0);

        return new SessionReadinessReport(
            IsReady: sessionReady,
            TotalSpecs: totalSpecs,
            FilledSpecs: filledSpecs,
            MissingSpecs: missingSpecs,
            Components: compReports,
            InvalidSpecs: invalidSpecs,
            Warnings: warnings.Count > 0 ? warnings : null);
    }

    private static List<SessionEditorSpecItem> BuildMergedOrderedItems(
        SessionComponent comp,
        List<PendingSpecItem> pendingList)
    {
        var entries = new List<(int SortOrder, int TieBreak, SessionEditorSpecItem Item)>();

        if (comp.SupportsArticleBlocks)
        {
            foreach (var block in comp.ArticleBlocks)
            {
                var topic = ArticleBlock.ToWireString(block.Kind);
                string? subtype = DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var desc)
                    ? desc.InferBlockSubtype(block)
                    : null;
                var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectBlockToDataObject(block));
                entries.Add((
                    block.Index,
                    0,
                    new SessionEditorSpecItem(
                        Id: block.Id,
                        Topic: topic,
                        InstanceNumber: 1,
                        Subtype: string.IsNullOrWhiteSpace(subtype) ? null : subtype,
                        Content: new SessionSpecContent(SpecContentMode.Data, Data: dataEl),
                        Notes: null,
                        StageIndex: block.StageIndex,
                        RefKey: block.RefKey,
                        IsValid: true)));
            }

            int linkBase = Math.Max(comp.ArticleBlocks.Count, pendingList.Count) + 1000;
            for (int i = 0; i < comp.LinkCards.Count; i++)
            {
                var card = comp.LinkCards[i];
                var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectLinkCardToDataObject(card));
                entries.Add((
                    linkBase + i + 1,
                    1,
                    new SessionEditorSpecItem(
                        Id: $"link_{card.Id}",
                        Topic: "link",
                        InstanceNumber: i + 1,
                        Subtype: null,
                        Content: new SessionSpecContent(SpecContentMode.Data, Data: dataEl),
                        Notes: null,
                        StageIndex: 0,
                        RefKey: card.Id,
                        IsValid: true)));
            }
        }

        if (comp.SupportsQuestions && comp.Quiz is not null)
        {
            foreach (var q in comp.Quiz.Questions)
            {
                var topic = Question.ToWireString(q.Type);
                string? subtype = DomainContentSpecRegistry.TryGetByQuestionType(q.Type, out var desc)
                    ? desc.InferQuestionSubtype(q)
                    : null;
                var dataEl = WorkspaceIrProjector.ToJsonElement(WorkspaceIrProjector.ProjectQuestionToDataObject(q));
                entries.Add((
                    q.Index,
                    2,
                    new SessionEditorSpecItem(
                        Id: q.Id,
                        Topic: topic,
                        InstanceNumber: 1,
                        Subtype: string.IsNullOrWhiteSpace(subtype) ? null : subtype,
                        Content: new SessionSpecContent(SpecContentMode.Data, Data: dataEl),
                        Notes: null,
                        StageIndex: q.StageIndex,
                        RefKey: q.RefKey,
                        IsValid: true)));
            }
        }

        foreach (var p in pendingList)
        {
            JsonElement? parsedData = null;
            if (!string.IsNullOrWhiteSpace(p.RawDataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(p.RawDataJson);
                    parsedData = doc.RootElement.Clone();
                }
                catch { /* keep null if corrupt */ }
            }

            bool isValid = string.IsNullOrWhiteSpace(p.ValidationError) && string.IsNullOrWhiteSpace(p.ValidationErrorCode);
            entries.Add((
                p.SortIndex,
                3,
                new SessionEditorSpecItem(
                    Id: p.Id,
                    Topic: p.Topic,
                    InstanceNumber: 1,
                    Subtype: p.Subtype,
                    Content: new SessionSpecContent(p.ContentMode, Data: parsedData, BodyFile: p.BodyFile),
                    Notes: p.Notes,
                    StageIndex: p.StageIndex,
                    RefKey: p.RefKey,
                    IsValid: isValid && p.ContentMode != SpecContentMode.None,
                    ValidationErrorCode: p.ValidationErrorCode,
                    ValidationError: p.ValidationError)));
        }

        entries.Sort((a, b) =>
        {
            int cmp = a.SortOrder.CompareTo(b.SortOrder);
            if (cmp != 0) return cmp;
            cmp = a.TieBreak.CompareTo(b.TieBreak);
            if (cmp != 0) return cmp;
            return string.Compare(a.Item.Id, b.Item.Id, StringComparison.OrdinalIgnoreCase);
        });

        var perTopic = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SessionEditorSpecItem>(entries.Count);
        foreach (var entry in entries)
        {
            int num = perTopic.GetValueOrDefault(entry.Item.Topic, 0) + 1;
            perTopic[entry.Item.Topic] = num;
            result.Add(entry.Item with { InstanceNumber = num });
        }

        return result;
    }
}

internal static class SessionDocumentResolver
{
    public static async Task<Result<SessionDocumentContext>> ResolveAsync(
        IWorkspaceRepository workspaceRepository,
        IWorkingDirectoryProvider workingDirectoryProvider,
        ManagedSessionResolver sessionResolver,
        string? sessionId,
        string? workspacePath,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var doc = await workspaceRepository.LoadSessionDocumentAsync(sessionId.Trim(), cancellationToken);
            return doc is null ? SessionErrors.NotFound(sessionId.Trim()) : doc;
        }

        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            var fullWs = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(workspacePath));
            var pointerId = sessionResolver.TryReadPointerSessionId(fullWs);
            if (!string.IsNullOrWhiteSpace(pointerId))
            {
                var doc = await workspaceRepository.LoadSessionDocumentAsync(pointerId, cancellationToken);
                if (doc is not null) return doc;
            }

            var dirDoc = await workspaceRepository.LoadSessionDocumentByDirectoryAsync(fullWs, cancellationToken);
            if (dirDoc is not null) return dirDoc;

            var dirName = Path.GetFileName(fullWs);
            if (!string.IsNullOrWhiteSpace(dirName))
            {
                var byName = await workspaceRepository.LoadSessionDocumentAsync(dirName, cancellationToken);
                if (byName is not null) return byName;
            }

            return !workingDirectoryProvider.DirectoryExists(fullWs)
                ? SessionAuthoringErrors.WorkspaceNotFound(fullWs)
                : SessionErrors.NotFound(dirName);
        }

        var resolved = await sessionResolver.ResolveTargetSessionAsync(null, null, cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;
        var targetDoc = await workspaceRepository.LoadSessionDocumentAsync(resolved.Value.SessionId, cancellationToken);
        return targetDoc is null ? SessionErrors.NotFound(resolved.Value.SessionId) : targetDoc;
    }
}

public sealed class GetSessionEditorHandler(
    IWorkspaceRepository workspaceRepository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    ManagedSessionResolver sessionResolver,
    LintHandler lintHandler)
{
    public async Task<Result<GetSessionEditorResponse>> HandleAsync(
        GetSessionEditorQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var docRes = await SessionDocumentResolver.ResolveAsync(
            workspaceRepository, workingDirectoryProvider, sessionResolver,
            query.SessionId, query.WorkspacePath, cancellationToken);
        if (!docRes.IsSuccess) return docRes.Error!;

        var doc = docRes.Value;
        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(doc.StorageDirectory, "AGENTS.md"));
        var snapshot = SessionDocumentProjector.ProjectSnapshot(doc, agentsExists);
        var lint = await lintHandler.LintSessionInMemoryAsync(doc.Session, doc.StorageDirectory, cancellationToken, checkAssetDirectory: false);
        var readiness = SessionDocumentProjector.EvaluateReadiness(snapshot, lint);

        return new GetSessionEditorResponse(doc.Session.Id, doc.StorageDirectory, snapshot, readiness, readiness.Warnings);
    }
}

public sealed class CheckSessionReadinessHandler(
    IWorkspaceRepository workspaceRepository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    ManagedSessionResolver sessionResolver,
    ISessionIrLoader sessionIrLoader,
    ISidecarFileReader sidecarFileReader,
    LintHandler lintHandler,
    IEntityLayoutOverrideValidator layoutOverrideValidator)
{
    public async Task<Result<SessionReadinessReport>> HandleAsync(
        CheckSessionReadinessQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.InlineSessionJson is not null || LooksLikeJsonFilePath(query.Target, workingDirectoryProvider))
        {
            var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
                workingDirectoryProvider,
                query.InlineSessionJson,
                query.Target,
                entityLabel: "Session JSON",
                missingInputErrorCode: "Session.InvalidInput",
                missingInputMessage: "Provide a session.json file path, '-' for stdin, or a Session ID.",
                cancellationToken: cancellationToken);
            if (!rawRes.IsSuccess) return rawRes.Error!;

            var baseDir = ResolveBaseDirectory(query);
            var irRes = await sessionIrLoader.LoadJsonAsync(
                rawRes.Value,
                baseDir,
                sourceLabel: string.IsNullOrWhiteSpace(query.Target) ? "session.json" : query.Target.Trim(),
                cancellationToken);

            return await EvaluateSessionIrReadinessAsync(irRes, baseDir, cancellationToken);
        }

        var sessionId = !string.IsNullOrWhiteSpace(query.SessionId)
            ? query.SessionId
            : (!string.IsNullOrWhiteSpace(query.Target) && query.Target.Trim().StartsWith("Session_", StringComparison.Ordinal)
                ? query.Target.Split('#')[0].Trim()
                : null);

        var docRes = await SessionDocumentResolver.ResolveAsync(
            workspaceRepository, workingDirectoryProvider, sessionResolver,
            sessionId, query.WorkspacePath, cancellationToken);
        if (!docRes.IsSuccess) return docRes.Error!;

        var doc = docRes.Value;
        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(doc.StorageDirectory, "AGENTS.md"));
        var snapshot = SessionDocumentProjector.ProjectSnapshot(doc, agentsExists);
        var lint = await lintHandler.LintSessionInMemoryAsync(doc.Session, doc.StorageDirectory, cancellationToken, checkAssetDirectory: false);
        return SessionDocumentProjector.EvaluateReadiness(snapshot, lint);
    }

    private string ResolveBaseDirectory(CheckSessionReadinessQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.WorkspacePath))
            return workingDirectoryProvider.NormalizeDirectoryPath(query.WorkspacePath);
        if (!string.IsNullOrWhiteSpace(query.Target) && !string.Equals(query.Target.Trim(), "-", StringComparison.Ordinal))
        {
            var resolved = workingDirectoryProvider.ResolvePath(query.Target.Trim());
            var dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrWhiteSpace(dir)) return dir;
        }
        return workingDirectoryProvider.GetCurrentDirectory();
    }

    private static bool LooksLikeJsonFilePath(string? target, IWorkingDirectoryProvider wd)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        var trimmed = target.Trim();
        if (trimmed == "-") return true;
        if (trimmed.StartsWith("Session_", StringComparison.Ordinal)) return false;
        if (trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return true;
        var resolved = wd.ResolvePath(trimmed);
        return wd.FileExists(resolved) || wd.DirectoryExists(resolved);
    }

    private async Task<Result<SessionReadinessReport>> EvaluateSessionIrReadinessAsync(
        SessionIrLoadResult irRes,
        string baseDirectory,
        CancellationToken ct)
    {
        if (irRes.Document is null)
        {
            if (irRes.Issues.Count == 0)
                return new Error("Json.InvalidPayload", "Unable to parse canonical Session IR JSON.", ErrorType.Validation);
            var first = irRes.Issues[0];
            return new Error(first.ErrorCode, $"{first.Path}: {first.Message}", ErrorType.Validation, Path: first.Path, Hint: first.Hint,
                Data: new SessionIrValidationErrorData(irRes.Issues.Count, irRes.Issues.Take(50).ToList()));
        }

        var allIssues = new List<SessionIrValidationIssue>(irRes.Issues);
        if (!string.IsNullOrWhiteSpace(baseDirectory))
            CollectConfinedAssetPathIssues(irRes.Document, baseDirectory, allIssues);

        for (int cIdx = 0; cIdx < irRes.Document.Components.Count; cIdx++)
        {
            var comp = irRes.Document.Components[cIdx];
            if (comp.Specs.Count == 0)
            {
                allIssues.Add(new SessionIrValidationIssue(
                    $"$.components[{cIdx}].specs",
                    "Lint.EmptyComponent",
                    $"Component '{comp.Id}' contains 0 specs.",
                    null,
                    comp.Id,
                    null));
            }
        }

        if (irRes.Spec is not null && !string.IsNullOrWhiteSpace(baseDirectory))
        {
            await MaterializeAndLintSessionIrAsync(irRes.Document, irRes.Spec, baseDirectory, allIssues, ct);
        }

        var issueBySpec = new Dictionary<(string CompId, string SpecId), SessionIrValidationIssue>();
        var specKeySet = new HashSet<(string CompId, string SpecId)>();
        foreach (var c in irRes.Document.Components)
        {
            foreach (var s in c.Specs)
                specKeySet.Add((c.Id, s.Id));
        }

        var unmappedIssues = new List<SessionReadinessIssue>();
        foreach (var iss in allIssues)
        {
            bool matchesSpec = !string.IsNullOrWhiteSpace(iss.ComponentId) &&
                               !string.IsNullOrWhiteSpace(iss.SpecId) &&
                               specKeySet.Contains((iss.ComponentId, iss.SpecId));
            if (matchesSpec)
            {
                issueBySpec.TryAdd((iss.ComponentId!, iss.SpecId!), iss);
            }
            else
            {
                unmappedIssues.Add(new SessionReadinessIssue(
                    iss.Path,
                    iss.ErrorCode,
                    iss.Message,
                    iss.ComponentId,
                    iss.SpecId,
                    iss.Hint));
            }
        }

        var compReports = new List<SessionComponentReadiness>(irRes.Document.Components.Count);
        int totalSpecs = 0, filledSpecs = 0, missingSpecs = 0, invalidSpecs = 0;

        foreach (var c in irRes.Document.Components)
        {
            SessionEnumParser.TryParseComponentKind(c.Kind, out var kind);
            var specReports = new List<SessionSpecReadinessItem>(c.Specs.Count);
            int compFilled = 0;
            foreach (var s in c.Specs)
            {
                totalSpecs++;
                var mode = !string.IsNullOrWhiteSpace(s.BodyFile)
                    ? SpecContentMode.BodyFile
                    : s.Data is not null ? SpecContentMode.Data : SpecContentMode.None;
                bool isFilled = mode != SpecContentMode.None;
                if (isFilled) { filledSpecs++; compFilled++; } else { missingSpecs++; }

                bool hasErr = issueBySpec.TryGetValue((c.Id, s.Id), out var iss);
                if (hasErr) invalidSpecs++;

                specReports.Add(new SessionSpecReadinessItem(
                    c.Id, c.Title, s.Id, s.Topic, s.InstanceNumber, s.Subtype,
                    isFilled, mode,
                    Reason: hasErr ? iss!.Message : (isFilled ? null : "No content authored yet."),
                    IsValid: !hasErr,
                    ValidationErrorCode: hasErr ? iss!.ErrorCode : null));
            }

            bool compReady = specReports.Count > 0 && specReports.All(x => x.IsFilled && x.IsValid);
            compReports.Add(new SessionComponentReadiness(c.Id, c.Title, kind, specReports.Count, compFilled, compReady, specReports));
        }

        invalidSpecs += unmappedIssues.Count;

        bool ready = allIssues.Count == 0 && missingSpecs == 0 && invalidSpecs == 0 &&
                     compReports.Count > 0 && compReports.All(c => c.IsReady);
        return new SessionReadinessReport(
            ready,
            totalSpecs,
            filledSpecs,
            missingSpecs,
            compReports,
            invalidSpecs,
            Issues: unmappedIssues.Count > 0 ? unmappedIssues : null);
    }

    private static void CollectConfinedAssetPathIssues(
        SessionIrDocument doc,
        string baseDirectory,
        List<SessionIrValidationIssue> issues)
    {
        for (int cIdx = 0; cIdx < doc.Components.Count; cIdx++)
        {
            var comp = doc.Components[cIdx];
            for (int sIdx = 0; sIdx < comp.Specs.Count; sIdx++)
            {
                var spec = comp.Specs[sIdx];
                if (spec.Data is not { } dataEl)
                    continue;
                ValidateJsonAssetPaths(
                    dataEl,
                    baseDirectory,
                    $"$.components[{cIdx}].specs[{sIdx}].data",
                    comp.Id,
                    spec.Id,
                    issues);
            }
        }
    }

    private static void ValidateJsonAssetPaths(
        JsonElement el,
        string baseDirectory,
        string jsonPath,
        string compId,
        string specId,
        List<SessionIrValidationIssue> issues)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    var childPath = $"{jsonPath}.{prop.Name}";
                    if (prop.Value.ValueKind == JsonValueKind.String &&
                        (string.Equals(prop.Name, "imagePath", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "masksPath", StringComparison.OrdinalIgnoreCase)))
                    {
                        var raw = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(raw) && !IsConfinedAssetPath(baseDirectory, raw))
                        {
                            issues.Add(new SessionIrValidationIssue(
                                childPath,
                                "Asset.InvalidPath",
                                $"Asset path '{raw}' is invalid or escapes workspace confinement.",
                                "Use a relative path inside the workspace directory (for example: './assets/diagram.png').",
                                compId,
                                specId));
                        }
                    }
                    else
                    {
                        ValidateJsonAssetPaths(prop.Value, baseDirectory, childPath, compId, specId, issues);
                    }
                }
                break;

            case JsonValueKind.Array:
                int idx = 0;
                foreach (var item in el.EnumerateArray())
                {
                    ValidateJsonAssetPaths(item, baseDirectory, $"{jsonPath}[{idx}]", compId, specId, issues);
                    idx++;
                }
                break;
        }
    }

    private static bool IsConfinedAssetPath(string baseDirectory, string rawPath)
    {
        var trimmed = rawPath.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            Path.IsPathRooted(trimmed))
        {
            return false;
        }

        return PathConfinement.TryResolveInside(baseDirectory, trimmed, out _);
    }

    private async Task MaterializeAndLintSessionIrAsync(
        SessionIrDocument doc,
        DeclarativeApplySpec spec,
        string baseDirectory,
        List<SessionIrValidationIssue> issues,
        CancellationToken ct)
    {
        var sessionRes = StudySession.Create("Session_check_inmemory", baseDirectory);
        if (!sessionRes.IsSuccess)
            return;
        var session = sessionRes.Value;

        if (!string.IsNullOrWhiteSpace(spec.Title))
        {
            var nameRes = session.SetName(spec.Title);
            if (!nameRes.IsSuccess)
                issues.Add(new SessionIrValidationIssue("$.title", nameRes.Error!.Code, nameRes.Error.Description, nameRes.Error.Hint));
        }

        if (spec.Description is not null)
        {
            var descRes = session.SetDescription(spec.Description);
            if (!descRes.IsSuccess)
                issues.Add(new SessionIrValidationIssue("$.description", descRes.Error!.Code, descRes.Error.Description, descRes.Error.Hint));
        }

        var targetLookup = new Dictionary<string, (string CompId, string SpecId)>(StringComparer.OrdinalIgnoreCase);
        var compIdToDocId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var comps = spec.Components ?? [];

        Task<Result<string?>> ResolveCheckImageAsync(string? rawPath, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return Task.FromResult(Result<string?>.Success(null));

            var trimmed = rawPath.Trim();
            if (!ConfinedFileResolver.TryResolveConfinedInputFile(trimmed, baseDirectory, baseDirectory, out var resolved))
                return Task.FromResult<Result<string?>>(new Error("Asset.InvalidPath", $"Image path '{rawPath}' must be relative and stay inside the workspace directory.", ErrorType.Validation));

            var rel = Path.GetRelativePath(baseDirectory, resolved).Replace('\\', '/');
            return Task.FromResult(Result<string?>.Success(rel));
        }

        for (int cIdx = 0; cIdx < comps.Count; cIdx++)
        {
            var compSpec = comps[cIdx];
            var docComp = cIdx < doc.Components.Count ? doc.Components[cIdx] : null;
            var docCompId = docComp?.Id ?? compSpec.Ref ?? $"c{cIdx + 1}";

            var kindStr = compSpec.Kind?.Trim().ToLowerInvariant();
            ComponentKind kind;
            QuizType? quizType = null;
            if (kindStr == "article")
            {
                kind = ComponentKind.Article;
            }
            else if (kindStr == "quiz")
            {
                kind = ComponentKind.Quiz;
                quizType = !string.IsNullOrWhiteSpace(compSpec.QuizType) && Quiz.TryParseQuizType(compSpec.QuizType, out var parsedQt)
                    ? parsedQt
                    : QuizType.Mixed;
            }
            else if (kindStr is "casestudy" or "case-study" or "case_study")
            {
                kind = ComponentKind.CaseStudy;
                quizType = QuizType.Mixed;
            }
            else
            {
                continue;
            }

            var compId = $"c{cIdx + 1}";
            var addCompRes = session.AddComponent(compId, kind, quizType);
            if (!addCompRes.IsSuccess)
            {
                issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}]", addCompRes.Error!.Code, addCompRes.Error.Description, addCompRes.Error.Hint, docCompId, null));
                continue;
            }

            var comp = addCompRes.Value;
            compIdToDocId[comp.Id] = docCompId;
            if (comp.Quiz is not null)
                compIdToDocId[comp.Quiz.Id] = docCompId;

            if (!string.IsNullOrWhiteSpace(compSpec.Ref))
                _ = comp.SetRefKey(compSpec.Ref);
            else if (!string.IsNullOrWhiteSpace(docCompId))
                _ = comp.SetRefKey(docCompId);

            if (!string.IsNullOrWhiteSpace(compSpec.Title))
                _ = comp.SetTitle(compSpec.Title);

            if (compSpec.LayoutOverrides is not null)
            {
                foreach (var (prop, val) in compSpec.LayoutOverrides)
                {
                    var lRes = comp.SetLayoutOverride(prop, val, layoutOverrideValidator);
                    if (!lRes.IsSuccess)
                        issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].layoutOverrides.{prop}", lRes.Error!.Code, lRes.Error.Description, lRes.Error.Hint, docCompId, null));
                }
            }

            var blockSpecIds = docComp is null
                ? []
                : docComp.Specs
                    .Where(s => ContentTopicCatalog.IsArticleTopic(s.Topic) && !string.Equals(s.Topic, "link", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.Id)
                    .ToList();
            var linkSpecIds = docComp is null
                ? []
                : docComp.Specs
                    .Where(s => string.Equals(s.Topic, "link", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.Id)
                    .ToList();
            var questionSpecIds = docComp is null
                ? []
                : docComp.Specs
                    .Where(s => ContentTopicCatalog.IsQuizTopic(s.Topic))
                    .Select(s => s.Id)
                    .ToList();

            if (comp.SupportsArticleBlocks)
            {
                int bi = 0;
                foreach (var b in compSpec.Blocks ?? [])
                {
                    var specId = bi < blockSpecIds.Count ? blockSpecIds[bi] : (b.Ref ?? $"block_{bi + 1}");
                    var blockId = $"{compId}_b{bi + 1}";
                    bi++;

                    var blockRes = await SpecMaterializer.MaterializeArticleBlockAsync(
                        comp, blockId, b, baseDirectory, baseDirectory, sidecarFileReader, ResolveCheckImageAsync, ct);
                    if (!blockRes.IsSuccess)
                    {
                        issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].specs[{specId}]", blockRes.Error!.Code, blockRes.Error.Description, blockRes.Error.Hint, docCompId, specId));
                        continue;
                    }
                    if (b.StageIndex > 0) blockRes.Value.SetStageIndex(b.StageIndex);
                    targetLookup[blockId] = (docCompId, specId);
                }

                int li = 0;
                foreach (var l in compSpec.Links ?? [])
                {
                    var specId = li < linkSpecIds.Count ? linkSpecIds[li] : $"link_{li + 1}";
                    li++;

                    string? resolvedImg = null;
                    if (!string.IsNullOrWhiteSpace(l.ImagePath))
                    {
                        var imgRes = await ResolveCheckImageAsync(l.ImagePath, ct);
                        if (!imgRes.IsSuccess)
                        {
                            issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].specs[{specId}]", imgRes.Error!.Code, imgRes.Error.Description, imgRes.Error.Hint, docCompId, specId));
                            continue;
                        }
                        resolvedImg = imgRes.Value;
                    }

                    var addLinkRes = comp.AddOrReplaceLinkCard(new ArticleLinkCard(l.Id, l.Title, l.Text, resolvedImg));
                    if (!addLinkRes.IsSuccess)
                    {
                        issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].specs[{specId}]", addLinkRes.Error!.Code, addLinkRes.Error.Description, addLinkRes.Error.Hint, docCompId, specId));
                        continue;
                    }
                    targetLookup[$"{comp.Id}:link:{l.Id}"] = (docCompId, specId);
                }
            }

            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                int qi = 0;
                foreach (var qSpec in compSpec.Questions ?? [])
                {
                    var specId = qi < questionSpecIds.Count ? questionSpecIds[qi] : (qSpec.Ref ?? $"q_{qi + 1}");
                    var qId = $"{compId}_q{qi + 1}";
                    qi++;

                    var matRes = await SpecMaterializer.MaterializeQuestionAsync(
                        qId, comp.Quiz.Id, comp.Quiz.Questions.Count + 1, qSpec, baseDirectory, baseDirectory, sidecarFileReader, ResolveCheckImageAsync, layoutOverrideValidator, ct);
                    if (!matRes.IsSuccess)
                    {
                        issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].specs[{specId}]", matRes.Error!.Code, matRes.Error.Description, matRes.Error.Hint, docCompId, specId));
                        continue;
                    }
                    if (qSpec.StageIndex > 0) matRes.Value.SetStageIndex(qSpec.StageIndex);
                    var insRes = comp.Quiz.InsertQuestion(matRes.Value);
                    if (!insRes.IsSuccess)
                    {
                        issues.Add(new SessionIrValidationIssue($"$.components[{cIdx}].specs[{specId}]", insRes.Error!.Code, insRes.Error.Description, insRes.Error.Hint, docCompId, specId));
                        continue;
                    }
                    targetLookup[qId] = (docCompId, specId);
                }
            }
        }

        var lintReport = await lintHandler.LintSessionInMemoryAsync(session, baseDirectory, ct, checkAssetDirectory: false);
        foreach (var li in lintReport.Issues)
        {
            if (!string.Equals(li.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                continue;

            if (TryResolveTargetOwner(li.TargetId, targetLookup, out var owner))
            {
                issues.Add(new SessionIrValidationIssue(
                    $"$.components[{owner.CompId}].specs[{owner.SpecId}]",
                    li.Code,
                    li.Message,
                    null,
                    owner.CompId,
                    owner.SpecId));
            }
            else if (compIdToDocId.TryGetValue(li.TargetId, out var mappedCompId))
            {
                issues.Add(new SessionIrValidationIssue(
                    $"$.components[{mappedCompId}]",
                    li.Code,
                    li.Message,
                    null,
                    mappedCompId,
                    null));
            }
            else
            {
                issues.Add(new SessionIrValidationIssue("$", li.Code, li.Message));
            }
        }
    }

    private static bool TryResolveTargetOwner(
        string targetId,
        Dictionary<string, (string CompId, string SpecId)> lookup,
        out (string CompId, string SpecId) owner)
    {
        if (lookup.TryGetValue(targetId, out owner))
            return true;

        int colonIdx = targetId.IndexOf(':');
        if (colonIdx > 0 && lookup.TryGetValue(targetId[..colonIdx], out owner))
            return true;

        return false;
    }
}

public sealed class MutateSessionAuthoringHandler(
    IWorkspaceRepository workspaceRepository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    ManagedSessionResolver sessionResolver,
    ISessionIrLoader sessionIrLoader,
    IContentInspector contentInspector,
    ISidecarFileReader sidecarFileReader,
    LintHandler lintHandler,
    IIdGenerator idGenerator,
    IEntityLayoutOverrideValidator layoutOverrideValidator,
    ITaxonomyRegistryStore? taxonomyRegistryStore = null,
    IUploadVaultStore? uploadVaultStore = null)
{
    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown" };
    private static readonly IReadOnlySet<string> ImageExtensions = MediaAssetTypes.ImageExtensions;
    private static readonly HashSet<string> BodyFileConflictingDataKeys = new(StringComparer.OrdinalIgnoreCase) { "text", "markdown", "body", "bodyFile", "content" };

    public async Task<Result<MutateSessionAuthoringResponse>> HandleAsync(
        MutateSessionAuthoringCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Mutation);

        var docRes = await SessionDocumentResolver.ResolveAsync(
            workspaceRepository, workingDirectoryProvider, sessionResolver,
            command.SessionId, command.WorkspacePath, cancellationToken);
        if (!docRes.IsSuccess) return docRes.Error!;

        var doc = docRes.Value;
        var session = doc.Session;
        var fullWs = doc.StorageDirectory;
        var pendingList = doc.PendingSpecs.ToList();
        var studioMeta = doc.StudioMeta;

        string summary;
        string? targetCompId = null;
        string? targetSpecId = null;

        switch (command.Mutation)
        {
            case SessionMutation.PatchMeta m:
            {
                if (m.HasTitle)
                {
                    var titleRes = SessionTitleValidator.ValidateOptional(m.Title, SessionAuthoringErrors.DefaultTitle);
                    if (!titleRes.IsSuccess) return titleRes.Error!;
                    session.SetName(titleRes.Value);
                }
                if (m.HasDescription)
                    session.SetDescription(m.Description ?? string.Empty);

                if (m.HasSubject || m.HasTopic)
                {
                    var sub = m.HasSubject ? m.Subject : session.Subject;
                    var top = m.HasTopic ? m.Topic : session.Topic;
                    if (!string.IsNullOrWhiteSpace(sub) || !string.IsNullOrWhiteSpace(top))
                    {
                        var subRes = TaxonomyNameValidator.ValidateRequired(sub, "subject");
                        if (!subRes.IsSuccess) return subRes.Error!;
                        var topRes = TaxonomyNameValidator.ValidateRequired(top, "topic");
                        if (!topRes.IsSuccess) return topRes.Error!;
                        string finalSub = subRes.Value, finalTop = topRes.Value;
                        if (taxonomyRegistryStore is not null)
                        {
                            var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(finalSub, finalTop, cancellationToken);
                            if (!taxRes.IsSuccess) return taxRes.Error!;
                            finalSub = taxRes.Value.SubjectName;
                            finalTop = taxRes.Value.TopicName;
                        }
                        session.SetTaxonomy(finalSub, finalTop);
                    }
                }

                studioMeta = studioMeta with
                {
                    SourceText = m.HasSourceText ? (string.IsNullOrWhiteSpace(m.SourceText) ? null : m.SourceText) : studioMeta.SourceText,
                    UsePdfExtraction = m.UsePdfExtraction ?? studioMeta.UsePdfExtraction,
                    WorkflowMode = m.WorkflowMode ?? studioMeta.WorkflowMode
                };
                summary = "Updated session metadata.";
                break;
            }

            case SessionMutation.AddComponent m:
            {
                var compId = GenerateComponentId(session, m.Kind);
                var addRes = session.AddComponent(compId, m.Kind, m.Kind is ComponentKind.Quiz or ComponentKind.CaseStudy ? QuizType.Mixed : null);
                if (!addRes.IsSuccess) return addRes.Error!;
                var comp = addRes.Value;
                var defaultTitle = m.Kind switch
                {
                    ComponentKind.Quiz => $"Quiz {session.Components.Count(c => c.Kind == ComponentKind.Quiz)}",
                    ComponentKind.CaseStudy => $"Case Study {session.Components.Count(c => c.Kind == ComponentKind.CaseStudy)}",
                    _ => $"Article {session.Components.Count(c => c.Kind == ComponentKind.Article)}"
                };
                comp.SetTitle(string.IsNullOrWhiteSpace(m.Title) ? defaultTitle : m.Title.Trim());
                targetCompId = comp.Id;
                summary = $"Added {m.Kind.ToString().ToLowerInvariant()} component '{comp.Title}' ({comp.Id}).";
                break;
            }

            case SessionMutation.RenameComponent m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.Title))
                    return SessionAuthoringErrors.InvalidInput("'rename-comp' requires componentId and a non-empty title.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);
                var setRes = comp.SetTitle(m.Title);
                if (!setRes.IsSuccess) return setRes.Error!;
                targetCompId = comp.Id;
                summary = $"Renamed component '{comp.Id}' to '{comp.Title}'.";
                break;
            }

            case SessionMutation.RemoveComponent m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId))
                    return SessionAuthoringErrors.InvalidInput("'rm-comp' requires componentId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);
                var delRes = session.DeleteComponent(comp.Id);
                if (!delRes.IsSuccess) return delRes.Error!;
                pendingList.RemoveAll(p => string.Equals(p.ComponentId, comp.Id, StringComparison.OrdinalIgnoreCase));
                targetCompId = comp.Id;
                summary = $"Removed component '{comp.Id}'.";
                break;
            }

            case SessionMutation.MoveComponent m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId))
                    return SessionAuthoringErrors.InvalidInput("'move-comp' requires componentId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);
                if (m.TargetIndex < 0 || m.TargetIndex >= session.Components.Count)
                    return SessionAuthoringErrors.InvalidIndex(m.TargetIndex, session.Components.Count);
                var moveRes = session.ReorderComponent(comp.Id, m.TargetIndex + 1, ReorderMode.Shift);
                if (!moveRes.IsSuccess) return moveRes.Error!;
                targetCompId = comp.Id;
                summary = $"Moved component '{comp.Id}' to index {m.TargetIndex}.";
                break;
            }

            case SessionMutation.AddSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.Topic))
                    return SessionAuthoringErrors.InvalidInput("'add-spec' requires componentId and topic.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);
                var normTopic = m.Topic.Trim().ToLowerInvariant();
                if (!SessionAuthoringErrors.IsValidTopicForKind(normTopic, comp.Kind))
                    return SessionAuthoringErrors.InvalidTopic(m.Topic, comp.Kind, comp.Id, comp.Title);

                int qty = Math.Clamp(m.Quantity <= 0 ? 1 : m.Quantity, 1, 50);
                string? effectiveSubtype = ResolveSubtype(m.Subtype, m.Modes);
                var mode = m.ContentMode ?? (m.Data is not null ? SpecContentMode.Data : !string.IsNullOrWhiteSpace(m.BodyFile) ? SpecContentMode.BodyFile : SpecContentMode.None);

                SessionSpecContent? validatedContent = null;
                if (mode != SpecContentMode.None)
                {
                    var contentRes = BuildValidatedContent(fullWs, mode, m.Data, m.BodyFile, normTopic);
                    if (!contentRes.IsSuccess) return contentRes.Error!;
                    validatedContent = contentRes.Value;
                }

                string? lastSpecId = null;
                for (int i = 0; i < qty; i++)
                {
                    int nextSort = GetNextSortIndex(comp, pendingList);
                    var specId = (i == 0 && !string.IsNullOrWhiteSpace(m.SpecId))
                        ? EnsureUniqueSpecId(m.SpecId.Trim(), session, pendingList)
                        : GenerateSpecId(normTopic, session, pendingList);
                    lastSpecId = specId;

                    if (validatedContent is not null && validatedContent.Mode != SpecContentMode.None)
                    {
                        await SaveSpecContentAsync(
                            session, comp, pendingList, fullWs, specId, normTopic, nextSort,
                            effectiveSubtype, m.Notes, refKey: null, stageIndex: 0,
                            validatedContent, cancellationToken);
                    }
                    else
                    {
                        pendingList.Add(PendingSpecItem.Create(
                            id: specId,
                            componentId: comp.Id,
                            sortIndex: nextSort,
                            topic: normTopic,
                            subtype: effectiveSubtype,
                            contentMode: SpecContentMode.None,
                            notes: m.Notes));
                    }
                }

                targetCompId = comp.Id;
                targetSpecId = lastSpecId;
                summary = qty == 1
                    ? $"Added '{normTopic}' spec '{lastSpecId}' to '{comp.Id}'."
                    : $"Added {qty} '{normTopic}' specs to '{comp.Id}'.";
                break;
            }

            case SessionMutation.UpdateSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return SessionAuthoringErrors.InvalidInput("'update-spec' requires componentId and specId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);

                var pending = FindPendingSpec(pendingList, comp.Id, m.SpecId);
                if (pending is not null)
                {
                    bool hasSub = m.HasSubtype || m.HasModes;
                    var sub = m.HasModes ? ResolveSubtype(m.Subtype, m.Modes) : m.Subtype;
                    pending.UpdateMetadata(sub, hasSub, m.Notes, m.HasNotes);
                    targetCompId = comp.Id;
                    targetSpecId = pending.Id;
                    summary = $"Updated spec '{pending.Id}'.";
                    break;
                }

                // For valid specs, verify it exists (subtype is inferred from data, notes are optional)
                if (!SpecExistsInComponent(comp, m.SpecId))
                    return SessionAuthoringErrors.SpecNotFound(comp.Id, m.SpecId);

                targetCompId = comp.Id;
                targetSpecId = m.SpecId;
                summary = $"Updated spec '{m.SpecId}'.";
                break;
            }

            case SessionMutation.RemoveSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return SessionAuthoringErrors.InvalidInput("'rm-spec' requires componentId and specId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);

                if (!RemoveSpecFromComponent(comp, pendingList, m.SpecId))
                    return SessionAuthoringErrors.SpecNotFound(comp.Id, m.SpecId);

                ReindexComponentSpecs(comp, pendingList);
                targetCompId = comp.Id;
                targetSpecId = m.SpecId;
                summary = $"Removed spec '{m.SpecId}' from '{comp.Id}'.";
                break;
            }

            case SessionMutation.MoveSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return SessionAuthoringErrors.InvalidInput("'move-spec' requires componentId and specId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);

                var items = CollectSortableSpecEntries(comp, pendingList);
                int fromIdx = items.FindIndex(x => string.Equals(x.Id, m.SpecId, StringComparison.OrdinalIgnoreCase));
                if (fromIdx < 0) return SessionAuthoringErrors.SpecNotFound(comp.Id, m.SpecId);
                if (m.TargetIndex < 0 || m.TargetIndex >= items.Count)
                    return SessionAuthoringErrors.InvalidIndex(m.TargetIndex, items.Count);

                var moving = items[fromIdx];
                items.RemoveAt(fromIdx);
                items.Insert(m.TargetIndex, moving);
                ApplySortOrder(items);

                targetCompId = comp.Id;
                targetSpecId = moving.Id;
                summary = $"Moved spec '{moving.Id}' to index {m.TargetIndex}.";
                break;
            }

            case SessionMutation.CloneSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return SessionAuthoringErrors.InvalidInput("'clone-spec' requires componentId and specId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);

                var clonedId = CloneSpecInComponent(session, comp, pendingList, m.SpecId);
                if (clonedId is null) return SessionAuthoringErrors.SpecNotFound(comp.Id, m.SpecId);

                ReindexComponentSpecs(comp, pendingList);
                targetCompId = comp.Id;
                targetSpecId = clonedId;
                summary = $"Cloned spec '{m.SpecId}' as '{clonedId}'.";
                break;
            }

            case SessionMutation.MoveSpecTo m:
            {
                if (string.IsNullOrWhiteSpace(m.SourceComponentId) || string.IsNullOrWhiteSpace(m.SpecId) || string.IsNullOrWhiteSpace(m.TargetComponentId))
                    return SessionAuthoringErrors.InvalidInput("'move-spec-to' requires sourceComponentId, specId, and targetComponentId.");
                var src = FindComponentIgnoreCase(session, m.SourceComponentId);
                if (src is null) return SessionAuthoringErrors.ComponentNotFound(m.SourceComponentId);
                var dst = FindComponentIgnoreCase(session, m.TargetComponentId);
                if (dst is null) return SessionAuthoringErrors.ComponentNotFound(m.TargetComponentId);

                var moveRes = MoveSpecBetweenComponents(src, dst, pendingList, m.SpecId, m.TargetIndex);
                if (!moveRes.IsSuccess) return moveRes.Error!;

                ReindexComponentSpecs(src, pendingList);
                ReindexComponentSpecs(dst, pendingList);
                targetCompId = dst.Id;
                targetSpecId = moveRes.Value;
                summary = $"Moved spec '{moveRes.Value}' from '{src.Id}' to '{dst.Id}'.";
                break;
            }

            case SessionMutation.SetSpecContent m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return SessionAuthoringErrors.InvalidInput("'set-content' requires componentId and specId.");
                var comp = FindComponentIgnoreCase(session, m.ComponentId);
                if (comp is null) return SessionAuthoringErrors.ComponentNotFound(m.ComponentId);

                var existing = FindExistingSpecDescriptor(comp, pendingList, m.SpecId);
                if (existing is null)
                    return SessionAuthoringErrors.SpecNotFound(comp.Id, m.SpecId);

                var contentRes = BuildValidatedContent(fullWs, m.ContentMode, m.Data, m.BodyFile, existing.Value.Topic);
                if (!contentRes.IsSuccess) return contentRes.Error!;

                await SaveSpecContentAsync(
                    session,
                    comp,
                    pendingList,
                    fullWs,
                    existing.Value.Id,
                    existing.Value.Topic,
                    existing.Value.SortIndex,
                    existing.Value.Subtype,
                    existing.Value.Notes,
                    existing.Value.RefKey,
                    existing.Value.StageIndex,
                    contentRes.Value,
                    cancellationToken);

                ReindexComponentSpecs(comp, pendingList);
                targetCompId = comp.Id;
                targetSpecId = existing.Value.Id;
                summary = $"Saved content for spec '{existing.Value.Id}'.";
                break;
            }

            default:
                return SessionAuthoringErrors.InvalidOp(command.Mutation.Op);
        }

        await workspaceRepository.SaveSessionDocumentAsync(session, pendingList, studioMeta, cancellationToken);
        await TryAppendLiveEventAsync(fullWs, command.Mutation.Op, summary, targetCompId, targetSpecId, cancellationToken);

        var updatedDoc = new SessionDocumentContext(session, pendingList, studioMeta, fullWs);
        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var snapshot = SessionDocumentProjector.ProjectSnapshot(updatedDoc, agentsExists);
        var lint = await lintHandler.LintSessionInMemoryAsync(session, fullWs, cancellationToken, checkAssetDirectory: false);
        var readiness = SessionDocumentProjector.EvaluateReadiness(snapshot, lint);

        return new MutateSessionAuthoringResponse(
            session.Id,
            fullWs,
            command.Mutation.Op,
            summary,
            targetCompId,
            targetSpecId,
            snapshot,
            readiness);
    }

    private async Task SaveSpecContentAsync(
        StudySession session,
        SessionComponent comp,
        List<PendingSpecItem> pendingList,
        string fullWs,
        string specId,
        string topic,
        int sortIndex,
        string? subtype,
        string? notes,
        string? refKey,
        int stageIndex,
        SessionSpecContent content,
        CancellationToken cancellationToken)
    {
        // Remove previous valid or pending copy of this spec before placing it in the right bucket
        RemoveSpecFromComponent(comp, pendingList, specId);

        if (content.Mode == SpecContentMode.None)
        {
            pendingList.Add(PendingSpecItem.Create(
                specId, comp.Id, sortIndex, topic, subtype,
                SpecContentMode.None, rawDataJson: null, bodyFile: null,
                notes: notes, refKey: refKey, stageIndex: stageIndex));
            return;
        }

        string? rawDataJson = content.Data is { ValueKind: JsonValueKind.Object } d ? d.GetRawText() : null;
        string? bodyFile = content.Mode == SpecContentMode.BodyFile ? content.BodyFile : null;

        var parseRes = await sessionIrLoader.ParseSpecDataAsync(
            topic,
            content.Data,
            bodyFile,
            fullWs,
            refKey ?? specId,
            cancellationToken: cancellationToken);

        if (!parseRes.IsSuccess)
        {
            pendingList.Add(PendingSpecItem.Create(
                specId, comp.Id, sortIndex, topic, subtype,
                content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                validationErrorCode: parseRes.Error!.Code,
                validationError: parseRes.Error!.Description));
            return;
        }

        var parsed = parseRes.Value;
        var blocks = parsed.Blocks ?? parsed.Components?.FirstOrDefault()?.Blocks;
        var links = parsed.Links ?? parsed.Components?.FirstOrDefault()?.Links;
        var questions = parsed.Questions ?? parsed.Components?.FirstOrDefault()?.Questions;

        Task<Result<string?>> ResolveImgAsync(string? rawPath, CancellationToken ct) =>
            WorkspaceAssetStaging.CopyConfinedImageAsync(
                rawPath, fullWs, fullWs, contentInspector, ct, fullWs, uploadVaultStore, session.Id);

        if (string.Equals(topic, "link", StringComparison.OrdinalIgnoreCase) && links is { Count: > 0 })
        {
            var l = links[0];
            string? stagedImg = l.ImagePath;
            if (!string.IsNullOrWhiteSpace(l.ImagePath))
            {
                var imgRes = await ResolveImgAsync(l.ImagePath, cancellationToken);
                if (!imgRes.IsSuccess)
                {
                    pendingList.Add(PendingSpecItem.Create(
                        specId, comp.Id, sortIndex, topic, subtype,
                        content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                        validationErrorCode: imgRes.Error!.Code,
                        validationError: imgRes.Error!.Description));
                    return;
                }
                stagedImg = imgRes.Value;
            }

            var addCardRes = comp.AddOrReplaceLinkCard(new ArticleLinkCard(l.Id, l.Title, l.Text, stagedImg));
            if (!addCardRes.IsSuccess)
            {
                pendingList.Add(PendingSpecItem.Create(
                    specId, comp.Id, sortIndex, topic, subtype,
                    content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                    validationErrorCode: addCardRes.Error!.Code,
                    validationError: addCardRes.Error!.Description));
            }
            return;
        }

        if (blocks is { Count: > 0 } && comp.SupportsArticleBlocks)
        {
            var bSpec = blocks[0];
            var savedBlockIndices = comp.ArticleBlocks.ToDictionary(b => b.Id, b => b.Index, StringComparer.OrdinalIgnoreCase);
            var matRes = await SpecMaterializer.MaterializeArticleBlockAsync(
                comp, specId, bSpec, fullWs, fullWs, sidecarFileReader, ResolveImgAsync, cancellationToken);
            if (!matRes.IsSuccess)
            {
                RestoreBlockIndices(comp, savedBlockIndices);
                pendingList.Add(PendingSpecItem.Create(
                    specId, comp.Id, sortIndex, topic, subtype,
                    content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                    validationErrorCode: matRes.Error!.Code,
                    validationError: matRes.Error!.Description));
                return;
            }

            RestoreBlockIndices(comp, savedBlockIndices);
            var block = matRes.Value;
            if (!string.IsNullOrWhiteSpace(refKey))
                block.SetRefKey(refKey);
            if (stageIndex > 0)
                block.SetStageIndex(stageIndex);
            ((IIndexedEntity)block).SetIndexInternal(Math.Max(1, sortIndex));
            return;
        }

        if (questions is { Count: > 0 } && comp.SupportsQuestions && comp.Quiz is not null)
        {
            var qSpec = questions[0];
            var matRes = await SpecMaterializer.MaterializeQuestionAsync(
                specId, comp.Quiz.Id, Math.Max(1, sortIndex), qSpec, fullWs, fullWs, sidecarFileReader, ResolveImgAsync, layoutOverrideValidator, cancellationToken);
            if (!matRes.IsSuccess)
            {
                pendingList.Add(PendingSpecItem.Create(
                    specId, comp.Id, sortIndex, topic, subtype,
                    content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                    validationErrorCode: matRes.Error!.Code,
                    validationError: matRes.Error!.Description));
                return;
            }

            var question = matRes.Value;
            if (!string.IsNullOrWhiteSpace(refKey))
                question.SetRefKey(refKey);
            if (stageIndex > 0)
                question.SetStageIndex(stageIndex);
            var savedQuestionIndices = comp.Quiz.Questions.ToDictionary(q => q.Id, q => q.Index, StringComparer.OrdinalIgnoreCase);
            var insertRes = comp.Quiz.InsertQuestion(question);
            if (!insertRes.IsSuccess)
            {
                RestoreQuestionIndices(comp.Quiz, savedQuestionIndices);
                pendingList.Add(PendingSpecItem.Create(
                    specId, comp.Id, sortIndex, topic, subtype,
                    content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
                    validationErrorCode: insertRes.Error!.Code,
                    validationError: insertRes.Error!.Description));
                return;
            }
            RestoreQuestionIndices(comp.Quiz, savedQuestionIndices);
            ((IIndexedEntity)question).SetIndexInternal(Math.Max(1, sortIndex));
            return;
        }

        pendingList.Add(PendingSpecItem.Create(
            specId, comp.Id, sortIndex, topic, subtype,
            content.Mode, rawDataJson, bodyFile, notes, refKey, stageIndex,
            validationErrorCode: "Spec.Unsupported",
            validationError: $"Could not materialize spec '{topic}' in {comp.Kind} component '{comp.Id}'."));
    }

    private Result<SessionSpecContent> BuildValidatedContent(
        string fullWs,
        SpecContentMode mode,
        JsonElement? data,
        string? bodyFile,
        string topic)
    {
        switch (mode)
        {
            case SpecContentMode.None:
                return new SessionSpecContent(SpecContentMode.None);

            case SpecContentMode.Data:
            {
                if (data is not { ValueKind: JsonValueKind.Object })
                    return SessionAuthoringErrors.InvalidInput("Content mode 'data' requires a JSON object in 'data'.");
                var normRes = NormalizeDataObjectFilePaths(fullWs, data.Value, requireExists: false);
                if (!normRes.IsSuccess) return normRes.Error!;
                return new SessionSpecContent(SpecContentMode.Data, Data: normRes.Value);
            }

            case SpecContentMode.BodyFile:
            {
                if (!ContentTopicCatalog.SupportsBodyFile(topic))
                    return SessionAuthoringErrors.InvalidInput($"Topic '{topic}' does not support bodyFile.");
                var mdRes = ValidateAndNormalizeWorkspaceFile(fullWs, bodyFile, isImage: false, requireExists: true);
                if (!mdRes.IsSuccess) return mdRes.Error!;

                JsonElement? normalizedMeta = null;
                if (data is { ValueKind: JsonValueKind.Object } metaObj)
                {
                    foreach (var prop in metaObj.EnumerateObject())
                    {
                        if (BodyFileConflictingDataKeys.Contains(prop.Name))
                            return SessionAuthoringErrors.InvalidInput($"Cannot combine inline body field '{prop.Name}' in 'data' with 'bodyFile'.");
                    }
                    var normMeta = NormalizeDataObjectFilePaths(fullWs, metaObj, requireExists: false);
                    if (!normMeta.IsSuccess) return normMeta.Error!;
                    normalizedMeta = normMeta.Value;
                }
                return new SessionSpecContent(SpecContentMode.BodyFile, Data: normalizedMeta, BodyFile: mdRes.Value);
            }

            default:
                return SessionAuthoringErrors.InvalidInput($"Unsupported content mode '{mode}'.");
        }
    }

    private Result<string> ValidateAndNormalizeWorkspaceFile(string fullWs, string? rawPath, bool isImage, bool requireExists)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return SessionAuthoringErrors.InvalidPath(rawPath ?? string.Empty, "Path cannot be empty.");

        if (!PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawPath, out var resolvedFull))
            return SessionAuthoringErrors.InvalidPath(rawPath, "Path escapes the active workspace directory.");

        var ext = Path.GetExtension(resolvedFull);
        var allowed = isImage ? ImageExtensions : MarkdownExtensions;
        if (string.IsNullOrWhiteSpace(ext) || !allowed.Contains(ext))
            return SessionAuthoringErrors.InvalidExtension(rawPath, isImage ? ".png/.jpg/.jpeg/.gif/.webp/.bmp/.svg" : ".md/.markdown");

        if (requireExists && !workingDirectoryProvider.FileExists(resolvedFull))
            return SessionAuthoringErrors.FileNotFound(rawPath);

        return Path.GetRelativePath(fullWs, resolvedFull).Replace('\\', '/');
    }

    private Result<JsonElement> NormalizeDataObjectFilePaths(string fullWs, JsonElement data, bool requireExists)
    {
        var node = JsonNode.Parse(data.GetRawText());
        if (node is not JsonObject rootObj)
            return SessionAuthoringErrors.InvalidInput("Spec content 'data' must be a JSON object.");

        var normRes = NormalizeNodePathsRecursive(fullWs, rootObj, requireExists);
        if (!normRes.IsSuccess) return normRes.Error!;

        using var doc = JsonDocument.Parse(rootObj.ToJsonString());
        return doc.RootElement.Clone();
    }

    private Result NormalizeNodePathsRecursive(string fullWs, JsonNode? node, bool requireExists)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(kv => kv.Key).ToList())
            {
                var child = obj[key];
                if (key == "imagePath" && child is JsonValue jv && jv.TryGetValue<string>(out var rawImg) && !string.IsNullOrWhiteSpace(rawImg))
                {
                    if (PathConfinement.IsPlaceholderAssetPath(rawImg))
                    {
                        obj[key] = PathConfinement.PlaceholderAssetPath;
                        continue;
                    }
                    if (PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawImg, out var resolvedImg))
                    {
                        var ext = Path.GetExtension(resolvedImg);
                        if (!string.IsNullOrWhiteSpace(ext) && ImageExtensions.Contains(ext))
                            obj[key] = Path.GetRelativePath(fullWs, resolvedImg).Replace('\\', '/');
                    }
                }
                else if (key == "masksPath" && child is JsonValue mv && mv.TryGetValue<string>(out var rawMask) && !string.IsNullOrWhiteSpace(rawMask))
                {
                    if (PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawMask, out var resolvedMask) &&
                        resolvedMask.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        obj[key] = Path.GetRelativePath(fullWs, resolvedMask).Replace('\\', '/');
                    }
                }
                else
                {
                    var sub = NormalizeNodePathsRecursive(fullWs, child, requireExists);
                    if (!sub.IsSuccess) return sub.Error!;
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var sub = NormalizeNodePathsRecursive(fullWs, item, requireExists);
                if (!sub.IsSuccess) return sub.Error!;
            }
        }
        return Result.Success();
    }

    private static SessionComponent? FindComponentIgnoreCase(StudySession session, string componentId) =>
        session.Components.FirstOrDefault(c => string.Equals(c.Id, componentId.Trim(), StringComparison.OrdinalIgnoreCase));

    private static PendingSpecItem? FindPendingSpec(List<PendingSpecItem> pendingList, string compId, string specId) =>
        pendingList.FirstOrDefault(p =>
            string.Equals(p.ComponentId, compId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Id, specId.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool SpecExistsInComponent(SessionComponent comp, string specId)
    {
        var trimmed = specId.Trim();
        if (comp.ArticleBlocks.Any(b => string.Equals(b.Id, trimmed, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (comp.Quiz?.Questions.Any(q => string.Equals(q.Id, trimmed, StringComparison.OrdinalIgnoreCase)) == true)
            return true;
        if (comp.LinkCards.Any(l => string.Equals($"link_{l.Id}", trimmed, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Id, trimmed, StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private readonly record struct ExistingSpecDescriptor(
        string Id,
        string Topic,
        int SortIndex,
        string? Subtype,
        string? Notes,
        string? RefKey,
        int StageIndex);

    private static ExistingSpecDescriptor? FindExistingSpecDescriptor(SessionComponent comp, List<PendingSpecItem> pendingList, string specId)
    {
        var trimmed = specId.Trim();
        var pending = FindPendingSpec(pendingList, comp.Id, trimmed);
        if (pending is not null)
        {
            return new ExistingSpecDescriptor(pending.Id, pending.Topic, pending.SortIndex, pending.Subtype, pending.Notes, pending.RefKey, pending.StageIndex);
        }

        var block = comp.ArticleBlocks.FirstOrDefault(b => string.Equals(b.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (block is not null)
        {
            var topic = ArticleBlock.ToWireString(block.Kind);
            string? sub = DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var d) ? d.InferBlockSubtype(block) : null;
            return new ExistingSpecDescriptor(block.Id, topic, block.Index, sub, null, block.RefKey, block.StageIndex);
        }

        var question = comp.Quiz?.Questions.FirstOrDefault(q => string.Equals(q.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (question is not null)
        {
            var topic = Question.ToWireString(question.Type);
            string? sub = DomainContentSpecRegistry.TryGetByQuestionType(question.Type, out var d) ? d.InferQuestionSubtype(question) : null;
            return new ExistingSpecDescriptor(question.Id, topic, question.Index, sub, null, question.RefKey, question.StageIndex);
        }

        var card = comp.LinkCards.FirstOrDefault(l =>
            string.Equals($"link_{l.Id}", trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(l.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (card is not null)
        {
            return new ExistingSpecDescriptor($"link_{card.Id}", "link", GetNextSortIndex(comp, pendingList), null, null, card.Id, 0);
        }

        return null;
    }

    private static bool RemoveSpecFromComponent(SessionComponent comp, List<PendingSpecItem> pendingList, string specId)
    {
        var trimmed = specId.Trim();
        int removedPending = pendingList.RemoveAll(p =>
            string.Equals(p.ComponentId, comp.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (removedPending > 0) return true;

        var block = comp.ArticleBlocks.FirstOrDefault(b => string.Equals(b.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (block is not null)
        {
            var saved = comp.ArticleBlocks.ToDictionary(b => b.Id, b => b.Index, StringComparer.OrdinalIgnoreCase);
            var ok = comp.DeleteBlock(block.Id).IsSuccess;
            RestoreBlockIndices(comp, saved);
            return ok;
        }

        var question = comp.Quiz?.Questions.FirstOrDefault(q => string.Equals(q.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (question is not null && comp.Quiz is not null)
        {
            var saved = comp.Quiz.Questions.ToDictionary(q => q.Id, q => q.Index, StringComparer.OrdinalIgnoreCase);
            var ok = comp.Quiz.DeleteQuestion(question.Id).IsSuccess;
            RestoreQuestionIndices(comp.Quiz, saved);
            return ok;
        }

        var cardIdx = comp.LinkCards.ToList().FindIndex(l =>
            string.Equals($"link_{l.Id}", trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(l.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (cardIdx >= 0)
        {
            var remaining = comp.LinkCards.Where((_, idx) => idx != cardIdx).ToList();
            return comp.SetLinkCards(remaining).IsSuccess;
        }

        return false;
    }

    private sealed record SortableSpecEntry(string Id, int SortIndex, Action<int> SetSortIndex);

    private static List<SortableSpecEntry> CollectSortableSpecEntries(SessionComponent comp, List<PendingSpecItem> pendingList)
    {
        var entries = new List<SortableSpecEntry>();
        foreach (var b in comp.ArticleBlocks)
            entries.Add(new SortableSpecEntry(b.Id, b.Index, idx => ((IIndexedEntity)b).SetIndexInternal(idx)));
        if (comp.Quiz is not null)
        {
            foreach (var q in comp.Quiz.Questions)
                entries.Add(new SortableSpecEntry(q.Id, q.Index, idx => ((IIndexedEntity)q).SetIndexInternal(idx)));
        }
        foreach (var p in pendingList.Where(p => string.Equals(p.ComponentId, comp.Id, StringComparison.OrdinalIgnoreCase)))
            entries.Add(new SortableSpecEntry(p.Id, p.SortIndex, idx => p.SetSortIndex(idx)));

        entries.Sort((a, b) => a.SortIndex.CompareTo(b.SortIndex));
        return entries;
    }

    private static void ApplySortOrder(List<SortableSpecEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
            entries[i].SetSortIndex(i + 1);
    }

    private static void ReindexComponentSpecs(SessionComponent comp, List<PendingSpecItem> pendingList)
    {
        var entries = CollectSortableSpecEntries(comp, pendingList);
        ApplySortOrder(entries);
    }

    private static void RestoreBlockIndices(SessionComponent comp, Dictionary<string, int> savedIndices)
    {
        foreach (var b in comp.ArticleBlocks)
        {
            if (savedIndices.TryGetValue(b.Id, out var idx))
                ((IIndexedEntity)b).SetIndexInternal(idx);
        }
    }

    private static void RestoreQuestionIndices(Quiz quiz, Dictionary<string, int> savedIndices)
    {
        foreach (var q in quiz.Questions)
        {
            if (savedIndices.TryGetValue(q.Id, out var idx))
                ((IIndexedEntity)q).SetIndexInternal(idx);
        }
    }

    private static string? CloneSpecInComponent(StudySession session, SessionComponent comp, List<PendingSpecItem> pendingList, string specId)
    {
        var trimmed = specId.Trim();
        var pending = FindPendingSpec(pendingList, comp.Id, trimmed);
        if (pending is not null)
        {
            var newId = GenerateSpecId(pending.Topic, session, pendingList);
            pendingList.Add(PendingSpecItem.Create(
                newId, comp.Id, pending.SortIndex + 1, pending.Topic, pending.Subtype,
                pending.ContentMode, pending.RawDataJson, pending.BodyFile, pending.Notes,
                refKey: null, stageIndex: pending.StageIndex,
                validationErrorCode: pending.ValidationErrorCode, validationError: pending.ValidationError));
            return newId;
        }

        var block = comp.ArticleBlocks.FirstOrDefault(b => string.Equals(b.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (block is not null)
        {
            var newId = GenerateSpecId(ArticleBlock.ToWireString(block.Kind), session, pendingList);
            var clone = block.CloneWithNewId(newId, comp.Id, newRefKey: null);
            var saved = comp.ArticleBlocks.ToDictionary(b => b.Id, b => b.Index, StringComparer.OrdinalIgnoreCase);
            comp.InsertBlockAt(clone);
            RestoreBlockIndices(comp, saved);
            ((IIndexedEntity)clone).SetIndexInternal(block.Index + 1);
            return newId;
        }

        var question = comp.Quiz?.Questions.FirstOrDefault(q => string.Equals(q.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (question is not null && comp.Quiz is not null)
        {
            var newId = GenerateSpecId(Question.ToWireString(question.Type), session, pendingList);
            var clone = question.CloneWithNewId(newId, comp.Quiz.Id, newRefKey: null);
            var saved = comp.Quiz.Questions.ToDictionary(q => q.Id, q => q.Index, StringComparer.OrdinalIgnoreCase);
            comp.Quiz.InsertQuestion(clone);
            RestoreQuestionIndices(comp.Quiz, saved);
            ((IIndexedEntity)clone).SetIndexInternal(question.Index + 1);
            return newId;
        }

        return null;
    }

    private static Result<string> MoveSpecBetweenComponents(
        SessionComponent src,
        SessionComponent dst,
        List<PendingSpecItem> pendingList,
        string specId,
        int? targetIndex)
    {
        var trimmed = specId.Trim();
        var pending = FindPendingSpec(pendingList, src.Id, trimmed);
        if (pending is not null)
        {
            if (!SessionAuthoringErrors.IsValidTopicForKind(pending.Topic, dst.Kind))
                return SessionAuthoringErrors.ComponentKindMismatch(src.Id, src.Kind, dst.Id, dst.Kind);
            pending.ReassignComponent(dst.Id);
            pending.SetSortIndex((targetIndex ?? GetNextSortIndex(dst, pendingList)) + 1);
            return pending.Id;
        }

        var block = src.ArticleBlocks.FirstOrDefault(b => string.Equals(b.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (block is not null)
        {
            if (!dst.SupportsArticleBlocks)
                return SessionAuthoringErrors.ComponentKindMismatch(src.Id, src.Kind, dst.Id, dst.Kind);
            var clone = block.CloneWithNewId(block.Id, dst.Id, block.RefKey);
            src.DeleteBlock(block.Id);
            dst.InsertBlockAt(clone);
            if (targetIndex.HasValue)
                ((IIndexedEntity)clone).SetIndexInternal(Math.Max(1, targetIndex.Value + 1));
            return clone.Id;
        }

        var question = src.Quiz?.Questions.FirstOrDefault(q => string.Equals(q.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (question is not null && src.Quiz is not null)
        {
            if (!dst.SupportsQuestions || dst.Quiz is null)
                return SessionAuthoringErrors.ComponentKindMismatch(src.Id, src.Kind, dst.Id, dst.Kind);
            var clone = question.CloneWithNewId(question.Id, dst.Quiz.Id, question.RefKey);
            src.Quiz.DeleteQuestion(question.Id);
            dst.Quiz.InsertQuestion(clone);
            if (targetIndex.HasValue)
                ((IIndexedEntity)clone).SetIndexInternal(Math.Max(1, targetIndex.Value + 1));
            return clone.Id;
        }

        return SessionAuthoringErrors.SpecNotFound(src.Id, specId);
    }

    private static int GetNextSortIndex(SessionComponent comp, List<PendingSpecItem> pendingList)
    {
        int max = 0;
        foreach (var b in comp.ArticleBlocks) max = Math.Max(max, b.Index);
        if (comp.Quiz is not null)
            foreach (var q in comp.Quiz.Questions) max = Math.Max(max, q.Index);
        foreach (var p in pendingList.Where(p => string.Equals(p.ComponentId, comp.Id, StringComparison.OrdinalIgnoreCase)))
            max = Math.Max(max, p.SortIndex);
        return max + 1;
    }

    private string GenerateComponentId(StudySession session, ComponentKind kind)
    {
        var prefix = kind switch
        {
            ComponentKind.Quiz => "quiz_",
            ComponentKind.CaseStudy => "cs",
            _ => "a"
        };
        var existing = session.Components.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < 10000; i++)
        {
            var candidate = $"{prefix}{i}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return idGenerator.NewComponentId();
    }

    private static HashSet<string> CollectAllSessionSpecIds(StudySession session, List<PendingSpecItem> pendingList)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in session.Components)
        {
            foreach (var b in c.ArticleBlocks) existing.Add(b.Id);
            if (c.Quiz is not null)
                foreach (var q in c.Quiz.Questions) existing.Add(q.Id);
        }
        foreach (var p in pendingList)
            existing.Add(p.Id);
        return existing;
    }

    private static string GenerateSpecId(string topic, StudySession session, List<PendingSpecItem> pendingList)
    {
        var existing = CollectAllSessionSpecIds(session, pendingList);
        for (int i = 1; i < 10000; i++)
        {
            var candidate = $"{topic}_{i}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{topic}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static string EnsureUniqueSpecId(string desiredId, StudySession session, List<PendingSpecItem> pendingList)
    {
        var existing = CollectAllSessionSpecIds(session, pendingList);
        if (!existing.Contains(desiredId)) return desiredId;
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{desiredId}_{i}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{desiredId}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static string? ResolveSubtype(string? explicitSubtype, IReadOnlyList<string>? modes)
    {
        if (modes is { Count: > 0 })
        {
            var clean = modes.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (clean.Count > 0) return string.Join(' ', clean);
        }
        return string.IsNullOrWhiteSpace(explicitSubtype) ? null : explicitSubtype.Trim();
    }

    private static async Task TryAppendLiveEventAsync(
        string fullWs,
        string op,
        string summary,
        string? componentId,
        string? specId,
        CancellationToken ct)
    {
        try
        {
            var metaDir = Path.Combine(fullWs, ".meloberry");
            if (!Directory.Exists(metaDir)) return;
            var eventsPath = Path.Combine(metaDir, "events.jsonl");
            var line = JsonSerializer.Serialize(new
            {
                ts = DateTimeOffset.UtcNow.ToString("O"),
                op,
                summary,
                componentId,
                specId
            }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
            await File.AppendAllTextAsync(eventsPath, line + Environment.NewLine, ct);
        }
        catch { /* best effort */ }
    }
}
