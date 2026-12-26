using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record ResolvedTargetSession(
    string SessionId,
    string StorageDirectory,
    string Source);

public sealed record SessionPointerDocument(string SessionId);

/// <summary>
/// Resolves managed sessions stored under <c>{AppDataDirectory}/sessions/&lt;sessionId&gt;</c>
/// from either an explicit <c>--session</c> ID or a disposable workbench <c>.meloberry-session</c> pointer file.
/// Never auto-targets the GUI active session; instead lists recent sessions with an advisory hint when ambiguous.
/// </summary>
public sealed class ManagedSessionResolver(
    IStoragePathProvider storagePaths,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceRepository workspaceRepository)
{
    public const string PointerFileName = ".meloberry-session";

    public string GetSessionDirectory(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return Path.Combine(storagePaths.SessionsDirectory, sessionId.Trim());
    }

    public string? TryReadPointerSessionId(string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : workingDirectoryProvider.NormalizeDirectoryPath(directory);

        var pointerPath = Path.Combine(dir, PointerFileName);
        if (!workingDirectoryProvider.FileExists(pointerPath))
            return null;

        return ReadPointerSessionIdFromFile(pointerPath);
    }

    public static string? ReadPointerSessionIdFromFile(string pointerPath)
    {
        if (string.IsNullOrWhiteSpace(pointerPath) || !File.Exists(pointerPath))
            return null;

        try
        {
            var raw = File.ReadAllText(pointerPath).Trim();
            if (string.IsNullOrWhiteSpace(raw)) return null;

            if (raw.StartsWith("{", StringComparison.Ordinal))
            {
                var doc = JsonSerializer.Deserialize<SessionPointerDocument>(raw, MeloberryJsonOptions.StrictCamelCase);
                return string.IsNullOrWhiteSpace(doc?.SessionId) ? null : doc.SessionId.Trim();
            }

            foreach (var line in raw.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("Session_", StringComparison.Ordinal))
                    return trimmed;
                if (trimmed.StartsWith("sessionId=", StringComparison.OrdinalIgnoreCase))
                    return trimmed["sessionId=".Length..].Trim();
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    public string WritePointerFile(string directory, string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var fullDir = Path.GetFullPath(directory.Trim());
        Directory.CreateDirectory(fullDir);
        var pointerPath = Path.Combine(fullDir, PointerFileName);
        var payload = JsonSerializer.Serialize(new SessionPointerDocument(sessionId.Trim()), MeloberryJsonOptions.StrictCamelCase);
        File.WriteAllText(pointerPath, payload + Environment.NewLine);
        return pointerPath;
    }

    public async Task<Result<(string? WorkspacePath, string? SessionId)>> ResolveDraftWorkspaceAsync(
        string? explicitSessionId,
        string? explicitWorkspacePath,
        bool allowPointerFallback = true,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(explicitSessionId))
        {
            var resolved = await ResolveTargetSessionAsync(explicitSessionId, workingDirectory: null, cancellationToken);
            if (!resolved.IsSuccess)
                return resolved.Error!;
            return (resolved.Value.StorageDirectory, resolved.Value.SessionId);
        }

        if (string.IsNullOrWhiteSpace(explicitWorkspacePath) && allowPointerFallback)
        {
            var pointerSessionId = TryReadPointerSessionId();
            if (!string.IsNullOrWhiteSpace(pointerSessionId))
            {
                var resolved = await ResolveTargetSessionAsync(pointerSessionId, workingDirectory: null, cancellationToken);
                if (resolved.IsSuccess)
                    return (resolved.Value.StorageDirectory, resolved.Value.SessionId);
            }
        }

        return (explicitWorkspacePath, null);
    }

    public async Task<Result<ResolvedTargetSession>> ResolveTargetSessionAsync(
        string? explicitSessionId = null,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(explicitSessionId))
        {
            var id = explicitSessionId.Trim();
            var entry = await workspaceRepository.GetCatalogEntryAsync(id, cancellationToken);
            var storageDir = entry?.StorageDirectory ?? GetSessionDirectory(id);
            return new ResolvedTargetSession(id, storageDir, "explicit");
        }

        var pointerId = TryReadPointerSessionId(workingDirectory);
        if (!string.IsNullOrWhiteSpace(pointerId))
        {
            var entry = await workspaceRepository.GetCatalogEntryAsync(pointerId, cancellationToken);
            var storageDir = entry?.StorageDirectory ?? GetSessionDirectory(pointerId);
            return new ResolvedTargetSession(pointerId, storageDir, "pointer");
        }

        var recent = await workspaceRepository.ListRecentSessionsAsync(limit: 10, cancellationToken);
        if (recent.Count == 0)
        {
            return new Error(
                "Session.TargetRequired",
                "No target session specified and no managed sessions exist yet.",
                ErrorType.Validation,
                Hint: "Create one with 'mby session create --title \"My Study Session\"' or pass '--session <id>'.");
        }

        var summaryLines = recent.Select(s =>
        {
            var title = string.IsNullOrWhiteSpace(s.Title) ? "(untitled)" : s.Title;
            var guiTag = s.IsActiveInGui ? " [open in Studio]" : string.Empty;
            var statusTag = string.Equals(s.Status, "Damaged", StringComparison.OrdinalIgnoreCase) ? " [DAMAGED]" : string.Empty;
            return $"{s.Id} - {title}{guiTag}{statusTag}";
        }).ToList();

        var recentBlock = string.Join(Environment.NewLine + "  - ", summaryLines);
        return new Error(
            "Session.TargetRequired",
            $"No target session specified. Recent sessions:{Environment.NewLine}  - {recentBlock}",
            ErrorType.Validation,
            Hint: "Pass '--session <SessionId>' or run 'mby session checkout <SessionId> -o <folder>' to link a disposable workbench folder.",
            Data: new { recentSessions = recent });
    }
}
