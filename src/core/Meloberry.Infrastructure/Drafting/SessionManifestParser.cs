using System.Text;
using Meloberry.Application.Drafting;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Drafting;

/// <summary>
/// Zero-dependency YAML parser for declarative Meloberry session manifests (session.yaml).
/// Collects all structural, scope, ID, and path issues in a single pass.
/// </summary>
public sealed class SessionManifestParser : ISessionManifestParser
{
    private sealed class RawSpec
    {
        public int Line { get; init; }
        public string? Id { get; set; }
        public string? Topic { get; set; }
        public string? Subtype { get; set; }
        public List<string>? Modes { get; set; }
        public string? Notes { get; set; }
        public string? File { get; set; }
        public string? Image { get; set; }
        public string? Caption { get; set; }
        public string? Alt { get; set; }
        public string? Raw { get; set; }
    }

    private sealed class RawComponent
    {
        public int Line { get; init; }
        public string? Kind { get; set; }
        public string? Id { get; set; }
        public string? Title { get; set; }
        public List<RawSpec> Specs { get; } = [];
    }

    public async Task<SessionManifestParseResult> ParseFileAsync(
        string manifestPath,
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        var fullWs = Path.GetFullPath(workspaceDirectory);
        var fullManifest = Path.GetFullPath(manifestPath);
        if (!File.Exists(fullManifest))
        {
            return new SessionManifestParseResult(null,
            [
                new DraftSpecValidationIssue("manifest", "file", "Manifest.FileNotFound",
                    $"Session manifest '{manifestPath}' was not found.",
                    "Verify the path to session.yaml and try again.")
            ]);
        }

        var rawText = (await File.ReadAllTextAsync(fullManifest, cancellationToken)).TrimStart('\uFEFF');
        return ParseText(rawText, fullWs);
    }

    public SessionManifestParseResult ParseText(string yamlText, string fullWs)
    {
        var issues = new List<DraftSpecValidationIssue>();
        if (string.IsNullOrWhiteSpace(yamlText))
        {
            issues.Add(new DraftSpecValidationIssue("manifest", "root", "Manifest.Empty",
                "Session manifest YAML is empty.",
                "Add 'title:' and 'components:' entries."));
            return new SessionManifestParseResult(null, issues);
        }

        var lines = yamlText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string? title = null;
        string? description = null;
        var rawComponents = new List<RawComponent>();

        RawComponent? currentComp = null;
        RawSpec? currentSpec = null;
        bool inComponents = false;
        bool inSpecs = false;
        int compListIndent = -1;
        int specListIndent = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            int lineNum = i + 1;
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            int indent = CountLeadingSpaces(rawLine);

            // Top-level keys
            if (indent == 0 && !trimmed.StartsWith('-'))
            {
                inComponents = false;
                inSpecs = false;
                currentComp = null;
                currentSpec = null;

                if (!TrySplitKeyValue(trimmed, out var key, out var val))
                {
                    issues.Add(new DraftSpecValidationIssue("manifest", $"line:{lineNum}", "Manifest.SyntaxError",
                        $"Line {lineNum}: expected 'key: value', got '{trimmed}'.",
                        "Use valid YAML 'key: value' syntax."));
                    continue;
                }

                switch (key.ToLowerInvariant())
                {
                    case "title" or "name":
                        title = Unquote(val);
                        break;
                    case "description" or "desc":
                        description = Unquote(val);
                        break;
                    case "components":
                        inComponents = true;
                        compListIndent = -1;
                        break;
                    default:
                        issues.Add(new DraftSpecValidationIssue("manifest", $"line:{lineNum}", "Manifest.UnknownKey",
                            $"Line {lineNum}: unknown top-level key '{key}'.",
                            "Allowed top-level keys: title, description, components."));
                        break;
                }
                continue;
            }

            if (!inComponents)
            {
                issues.Add(new DraftSpecValidationIssue("manifest", $"line:{lineNum}", "Manifest.SyntaxError",
                    $"Line {lineNum}: unexpected indented content outside 'components:'.",
                    "Declare 'components:' before listing article/quiz entries."));
                continue;
            }

            // Detect component item vs spec item
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed == "-")
            {
                if (inSpecs && (specListIndent < 0 || indent >= specListIndent) && currentComp is not null && indent > compListIndent)
                {
                    if (specListIndent < 0) specListIndent = indent;
                    currentSpec = new RawSpec { Line = lineNum };
                    currentComp.Specs.Add(currentSpec);

                    var rest = trimmed.Length > 1 ? trimmed[1..].Trim() : string.Empty;
                    if (rest.StartsWith('{') && rest.EndsWith('}'))
                    {
                        ParseFlowMappingIntoSpec(rest[1..^1], currentSpec, lineNum, issues);
                    }
                    else if (rest.Length > 0)
                    {
                        ApplySpecKeyValue(rest, currentSpec, lines, ref i, indent, lineNum, issues);
                    }
                    continue;
                }

                // New component
                if (compListIndent < 0) compListIndent = indent;
                inSpecs = false;
                specListIndent = -1;
                currentSpec = null;
                currentComp = new RawComponent { Line = lineNum };
                rawComponents.Add(currentComp);

                var compRest = trimmed.Length > 1 ? trimmed[1..].Trim() : string.Empty;
                if (compRest.Length > 0)
                {
                    ApplyComponentKeyValue(compRest, currentComp, ref inSpecs, ref specListIndent, lineNum, issues);
                }
                continue;
            }

            // Indented key: value under current spec or current component
            if (inSpecs && currentSpec is not null && indent > specListIndent)
            {
                ApplySpecKeyValue(trimmed, currentSpec, lines, ref i, indent, lineNum, issues);
            }
            else if (currentComp is not null)
            {
                if (inSpecs && indent <= compListIndent + 2)
                {
                    inSpecs = false;
                    currentSpec = null;
                }
                ApplyComponentKeyValue(trimmed, currentComp, ref inSpecs, ref specListIndent, lineNum, issues);
            }
        }

        if (rawComponents.Count == 0)
        {
            issues.Add(new DraftSpecValidationIssue("manifest", "components", "Manifest.NoComponents",
                "Session manifest must declare at least one component under 'components:'.",
                "Add an article or quiz component with specs."));
            return new SessionManifestParseResult(null, issues);
        }

        // Convert raw components into WorkspaceDraft, collecting ALL structural/scope/ID/path issues
        var components = new List<BlueprintComponent>(rawComponents.Count);
        var allExplicitCompIds = new HashSet<string>(
            rawComponents.Where(c => !string.IsNullOrWhiteSpace(c.Id)).Select(c => c.Id!.Trim()),
            StringComparer.OrdinalIgnoreCase);
        var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int articleSeq = 0;
        int quizSeq = 0;

        for (int cIdx = 0; cIdx < rawComponents.Count; cIdx++)
        {
            var rc = rawComponents[cIdx];
            if (!DraftEnumParser.TryParseComponentKind(rc.Kind, out var compKind))
            {
                issues.Add(new DraftSpecValidationIssue(rc.Id ?? $"comp_{cIdx + 1}", $"line:{rc.Line}", "Manifest.InvalidComponentKind",
                    $"Component at line {rc.Line} has invalid kind '{rc.Kind ?? ""}'.",
                    "Use 'article' or 'quiz'."));
                continue;
            }

            string compId;
            if (string.IsNullOrWhiteSpace(rc.Id))
            {
                do
                {
                    if (compKind == BlueprintComponentKind.Article) articleSeq++; else quizSeq++;
                    compId = compKind == BlueprintComponentKind.Article ? $"a{articleSeq}" : $"q{quizSeq}";
                }
                while (usedCompIds.Contains(compId) || allExplicitCompIds.Contains(compId));
            }
            else
            {
                if (compKind == BlueprintComponentKind.Article) articleSeq++; else quizSeq++;
                compId = rc.Id.Trim().ToLowerInvariant();
                if (!IsValidComponentSlug(compId))
                {
                    issues.Add(new DraftSpecValidationIssue(rc.Id.Trim(), $"line:{rc.Line}", "Manifest.InvalidComponentId",
                        $"Component id '{rc.Id.Trim()}' at line {rc.Line} must match {RefKeyValidator.Pattern}.",
                        $"Use a lowercase slug such as '{RefKeyValidator.SuggestSlug(rc.Id, compKind == BlueprintComponentKind.Article ? "art" : "quiz")}'."));
                }
            }

            if (!usedCompIds.Add(compId))
            {
                issues.Add(new DraftSpecValidationIssue(compId, $"line:{rc.Line}", "Manifest.DuplicateComponentId",
                    $"Duplicate component id '{compId}' at line {rc.Line}.",
                    "Assign a unique id to each component."));
            }

            string compTitle = string.IsNullOrWhiteSpace(rc.Title)
                ? (compKind == BlueprintComponentKind.Article ? $"Article {articleSeq}" : $"Quiz {quizSeq}")
                : rc.Title.Trim();

            var items = new List<BlueprintSpecInstance>(rc.Specs.Count);
            var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var topicOrder = new List<string>();
            var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var notesByTopic = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var modesByTopic = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var rs in rc.Specs)
            {
                var topic = (rs.Topic ?? string.Empty).Trim().ToLowerInvariant();
                if (!WorkspaceDraft.IsValidTopicForKind(topic, compKind))
                {
                    var err = DraftErrors.InvalidTopic(rs.Topic ?? string.Empty, compKind, compId, compTitle);
                    issues.Add(new DraftSpecValidationIssue(compId, rs.Id ?? $"line:{rs.Line}", err.Code, err.Description, err.Hint));
                    continue;
                }

                if (!perTopicCounts.ContainsKey(topic))
                    topicOrder.Add(topic);
                perTopicCounts[topic] = perTopicCounts.GetValueOrDefault(topic, 0) + 1;
                string specId;
                if (!string.IsNullOrWhiteSpace(rs.Id))
                {
                    var normRes = RefKeyValidator.ValidateAndNormalize(rs.Id);
                    if (!normRes.IsSuccess)
                    {
                        issues.Add(new DraftSpecValidationIssue(compId, rs.Id, normRes.Error!.Code, normRes.Error!.Description, normRes.Error!.Hint));
                        specId = $"{topic}_{perTopicCounts[topic]}";
                    }
                    else
                    {
                        specId = normRes.Value!;
                    }
                }
                else
                {
                    specId = $"{topic}_{perTopicCounts[topic]}";
                }

                if (!usedSpecIds.Add(specId))
                {
                    issues.Add(new DraftSpecValidationIssue(compId, specId, "Manifest.DuplicateSpecId",
                        $"Duplicate spec id '{specId}' in component '{compId}' (line {rs.Line}).",
                        "Assign a unique id to each spec within a component."));
                    continue;
                }

                BlueprintContentSource? content = BuildSpecContent(fullWs, compId, specId, topic, rs, issues);

                if (!string.IsNullOrWhiteSpace(rs.Notes))
                    notesByTopic[topic] = rs.Notes.Trim();
                if (rs.Modes is { Count: > 0 })
                    modesByTopic[topic] = rs.Modes;

                items.Add(new BlueprintSpecInstance(
                    Id: specId,
                    Topic: topic,
                    InstanceNumber: perTopicCounts[topic],
                    Subtype: string.IsNullOrWhiteSpace(rs.Subtype) ? null : rs.Subtype.Trim(),
                    Content: content));
            }

            var selections = new List<BlueprintSelection>(topicOrder.Count);
            foreach (var t in topicOrder)
            {
                notesByTopic.TryGetValue(t, out var topicNotes);
                modesByTopic.TryGetValue(t, out var topicModes);
                selections.Add(new BlueprintSelection(
                    Topic: t,
                    Enabled: true,
                    DesiredCount: perTopicCounts[t],
                    Notes: topicNotes,
                    Modes: topicModes));
            }

            components.Add(new BlueprintComponent(
                Id: compId,
                Kind: compKind,
                Title: compTitle,
                Selections: selections,
                OrderedItems: items));
        }

        var snapshot = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: string.IsNullOrWhiteSpace(title) ? "Study Module" : title.Trim(),
            Description: string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            WorkingDirectory: fullWs,
            Components: components);

        var draft = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: fullWs);
        return new SessionManifestParseResult(draft, issues);
    }

    private static BlueprintContentSource? BuildSpecContent(
        string fullWs,
        string compId,
        string specId,
        string topic,
        RawSpec rs,
        List<DraftSpecValidationIssue> issues)
    {
        bool hasImage = !string.IsNullOrWhiteSpace(rs.Image);
        bool hasFile = !string.IsNullOrWhiteSpace(rs.File);
        bool hasRaw = rs.Raw is not null;

        if (hasImage && hasFile)
        {
            issues.Add(new DraftSpecValidationIssue(compId, specId, "Manifest.ConflictingContent",
                "Spec specifies both 'image' and 'file'.",
                "Use either 'file:' (with image attributes inside the Markdown) or 'image:' (with optional 'raw:')."));
            return null;
        }

        if (hasFile && hasRaw)
        {
            issues.Add(new DraftSpecValidationIssue(compId, specId, "Manifest.ConflictingContent",
                "Spec specifies both 'file' and 'raw'.",
                "Choose either 'file:' or inline 'raw:', not both."));
            return null;
        }

        if (hasImage)
        {
            var imgPath = rs.Image!.Trim();
            if (!PathConfinement.TryResolveInside(fullWs, imgPath, out var fullImg))
            {
                issues.Add(new DraftSpecValidationIssue(compId, specId, "Draft.InvalidPath",
                    $"Image path '{imgPath}' escapes workspace root.",
                    "Use a workspace-relative path such as 'assets/fig1.png'."));
                return null;
            }
            if (!File.Exists(fullImg))
            {
                issues.Add(new DraftSpecValidationIssue(compId, specId, "Draft.ImageNotFound",
                    $"Referenced image '{imgPath}' was not found.",
                    "Extract or place the image in ./assets/ before syncing."));
                return null;
            }

            if (topic is not ("image" or "link") && string.IsNullOrWhiteSpace(rs.Raw))
            {
                issues.Add(new DraftSpecValidationIssue(compId, specId, "Draft.MissingBody",
                    $"Attached image on '{topic}' requires accompanying 'raw:' Markdown body text.",
                    "Add a 'raw: |' body or author this spec via 'file:' referencing a fenced Markdown file."));
                return null;
            }

            var relImg = ContentTopicCatalog.NormalizeRelativeAssetPath(Path.GetRelativePath(fullWs, fullImg)) ?? imgPath;
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.ImageFile,
                RawText: rs.Raw,
                ImagePath: relImg,
                Caption: string.IsNullOrWhiteSpace(rs.Caption) ? null : rs.Caption.Trim(),
                AltText: string.IsNullOrWhiteSpace(rs.Alt) ? null : rs.Alt.Trim());
        }

        if (hasFile)
        {
            var filePath = rs.File!.Trim();
            if (!PathConfinement.TryResolveInside(fullWs, filePath, out var fullFile))
            {
                issues.Add(new DraftSpecValidationIssue(compId, specId, "Draft.InvalidPath",
                    $"Markdown file path '{filePath}' escapes workspace root.",
                    "Use a workspace-relative path such as 'content/01.md'."));
                return null;
            }
            if (!File.Exists(fullFile))
            {
                issues.Add(new DraftSpecValidationIssue(compId, specId, "Draft.FileNotFound",
                    $"Referenced Markdown file '{filePath}' was not found.",
                    "Create the referenced .md file before syncing."));
                return null;
            }

            var relFile = ContentTopicCatalog.NormalizeRelativeAssetPath(Path.GetRelativePath(fullWs, fullFile)) ?? filePath;
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.MarkdownFile,
                MarkdownFilePath: relFile);
        }

        if (hasRaw)
        {
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: rs.Raw);
        }

        return null;
    }

    private static void ApplyComponentKeyValue(
        string text,
        RawComponent comp,
        ref bool inSpecs,
        ref int specListIndent,
        int lineNum,
        List<DraftSpecValidationIssue> issues)
    {
        if (!TrySplitKeyValue(text, out var key, out var val))
        {
            issues.Add(new DraftSpecValidationIssue(comp.Id ?? $"line:{comp.Line}", $"line:{lineNum}", "Manifest.SyntaxError",
                $"Line {lineNum}: expected 'key: value', got '{text}'."));
            return;
        }

        switch (key.ToLowerInvariant())
        {
            case "kind":
                comp.Kind = Unquote(val);
                break;
            case "id":
                comp.Id = Unquote(val);
                break;
            case "title":
                comp.Title = Unquote(val);
                break;
            case "specs":
                inSpecs = true;
                specListIndent = -1;
                break;
            default:
                issues.Add(new DraftSpecValidationIssue(comp.Id ?? $"line:{comp.Line}", $"line:{lineNum}", "Manifest.UnknownKey",
                    $"Line {lineNum}: unknown component key '{key}'.",
                    "Allowed component keys: kind, id, title, specs."));
                break;
        }
    }

    private static void ApplySpecKeyValue(
        string text,
        RawSpec spec,
        string[] lines,
        ref int lineIndex,
        int keyIndent,
        int lineNum,
        List<DraftSpecValidationIssue> issues)
    {
        if (!TrySplitKeyValue(text, out var key, out var val))
        {
            issues.Add(new DraftSpecValidationIssue("manifest", spec.Id ?? $"line:{lineNum}", "Manifest.SyntaxError",
                $"Line {lineNum}: expected 'key: value', got '{text}'."));
            return;
        }

        var lowerKey = key.ToLowerInvariant();
        if (lowerKey == "raw" && (val == "|" || val == "|-"))
        {
            var sb = new StringBuilder();
            int blockIndent = -1;
            while (lineIndex + 1 < lines.Length)
            {
                var nextRaw = lines[lineIndex + 1];
                if (string.IsNullOrWhiteSpace(nextRaw))
                {
                    sb.AppendLine();
                    lineIndex++;
                    continue;
                }
                int nextIndent = CountLeadingSpaces(nextRaw);
                if (nextIndent <= keyIndent)
                    break;
                if (blockIndent < 0) blockIndent = nextIndent;
                sb.AppendLine(StripLeadingIndentColumns(nextRaw, blockIndent));
                lineIndex++;
            }
            spec.Raw = sb.ToString().TrimEnd('\r', '\n');
            return;
        }

        AssignSpecField(spec, lowerKey, Unquote(val), lineNum, issues);
    }

    private static void ParseFlowMappingIntoSpec(
        string inner,
        RawSpec spec,
        int lineNum,
        List<DraftSpecValidationIssue> issues)
    {
        foreach (var pair in SplitFlowEntries(inner))
        {
            var trimmed = pair.Trim();
            if (trimmed.Length == 0) continue;
            if (!TrySplitKeyValue(trimmed, out var key, out var val))
            {
                issues.Add(new DraftSpecValidationIssue("manifest", spec.Id ?? $"line:{lineNum}", "Manifest.SyntaxError",
                    $"Line {lineNum}: invalid flow mapping entry '{trimmed}'."));
                continue;
            }
            AssignSpecField(spec, key.ToLowerInvariant(), Unquote(val), lineNum, issues);
        }
    }

    private static void AssignSpecField(
        RawSpec spec,
        string lowerKey,
        string value,
        int lineNum,
        List<DraftSpecValidationIssue> issues)
    {
        switch (lowerKey)
        {
            case "id": spec.Id = value; break;
            case "topic": spec.Topic = value; break;
            case "subtype": spec.Subtype = value; break;
            case "notes": spec.Notes = value; break;
            case "file" or "filepath": spec.File = value; break;
            case "image" or "imagepath": spec.Image = value; break;
            case "caption": spec.Caption = value; break;
            case "alt": spec.Alt = value; break;
            case "raw" or "rawmarkdown": spec.Raw = value; break;
            case "modes":
                var cleaned = value.Trim();
                if (cleaned.StartsWith('[') && cleaned.EndsWith(']'))
                    cleaned = cleaned[1..^1];
                spec.Modes = cleaned.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(Unquote)
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .ToList();
                break;
            default:
                issues.Add(new DraftSpecValidationIssue("manifest", spec.Id ?? $"line:{lineNum}", "Manifest.UnknownKey",
                    $"Line {lineNum}: unknown spec key '{lowerKey}'.",
                    "Allowed spec keys: id, topic, subtype, modes, notes, file, image, caption, alt, raw."));
                break;
        }
    }

    private static List<string> SplitFlowEntries(string text)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        char? quote = null;
        int bracketDepth = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote.HasValue)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < text.Length)
                {
                    sb.Append(text[++i]);
                }
                else if (c == quote.Value)
                {
                    quote = null;
                }
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                sb.Append(c);
            }
            else if (c == '[')
            {
                bracketDepth++;
                sb.Append(c);
            }
            else if (c == ']')
            {
                bracketDepth = Math.Max(0, bracketDepth - 1);
                sb.Append(c);
            }
            else if (c == ',' && bracketDepth == 0)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }

    private static bool TrySplitKeyValue(string text, out string key, out string val)
    {
        int idx = text.IndexOf(':');
        if (idx <= 0)
        {
            key = string.Empty;
            val = string.Empty;
            return false;
        }
        key = text[..idx].Trim();
        val = StripInlineComment(text[(idx + 1)..].Trim());
        return key.Length > 0;
    }

    private static string StripInlineComment(string val)
    {
        if (val.Length == 0) return val;
        char? quote = null;
        for (int i = 0; i < val.Length; i++)
        {
            char c = val[i];
            if (quote.HasValue)
            {
                if (quote.Value == '"' && c == '\\' && i + 1 < val.Length)
                {
                    i++;
                    continue;
                }
                if (quote.Value == '\'' && c == '\'' && i + 1 < val.Length && val[i + 1] == '\'')
                {
                    i++;
                    continue;
                }
                if (c == quote.Value)
                    quote = null;
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(val[i - 1])))
            {
                return val[..i].TrimEnd();
            }
        }
        return val;
    }

    private static string Unquote(string val)
    {
        var s = val.Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            var inner = s[1..^1];
            var sb = new StringBuilder(inner.Length);
            for (int i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '\\' && i + 1 < inner.Length)
                {
                    char next = inner[++i];
                    sb.Append(next switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => next
                    });
                }
                else
                {
                    sb.Append(inner[i]);
                }
            }
            return sb.ToString();
        }
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
        {
            return s[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }
        return s;
    }

    private static bool IsValidComponentSlug(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > RefKeyValidator.MaxLength)
            return false;
        char first = id[0];
        if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
            return false;
        for (int i = 1; i < id.Length; i++)
        {
            char c = id[i];
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_'))
                return false;
        }
        return true;
    }

    private static string StripLeadingIndentColumns(string line, int maxColumns)
    {
        int cols = 0;
        int idx = 0;
        while (idx < line.Length && cols < maxColumns)
        {
            if (line[idx] == ' ')
            {
                cols++;
                idx++;
            }
            else if (line[idx] == '\t')
            {
                cols += 2;
                idx++;
            }
            else
            {
                break;
            }
        }
        return line[idx..];
    }

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        foreach (char c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 2;
            else break;
        }
        return count;
    }
}
