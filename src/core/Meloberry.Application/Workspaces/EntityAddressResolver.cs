using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record ResolvedEntity(
    string EntityKind,
    string EntityId,
    string WorkspaceId,
    string StorageDirectory,
    StudySession? Session = null,
    SessionComponent? Component = null,
    ArticleBlock? ArticleBlock = null,
    Quiz? Quiz = null,
    Question? Question = null);

public sealed partial class EntityAddressResolver(
    IWorkspaceRepository repository,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    [GeneratedRegex(@"^c(?<c>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ComponentPathRegex();

    [GeneratedRegex(@"^c(?<c>\d+)\.b(?<b>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex BlockPathRegex();

    [GeneratedRegex(@"^c(?<c>\d+)\.q(?<q>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ComponentQuestionPathRegex();

    public async Task<Result<ResolvedEntity>> ResolveAsync(string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address))
            return AddressErrors.InvalidAddress(address);

        var trimmed = address.Trim();

        // Direct workspace folder path (checked before splitting on '#' in case parent folders contain '#')
        if (TryExtractWorkspaceDirectory(trimmed, out var directWsId, out var directParentDir))
        {
            await repository.ListWorkspacesAsync(directParentDir, includeAll: false, cancellationToken);
            return await ResolveDirectSessionIdAsync(directWsId, cancellationToken);
        }

        int hashIndex = trimmed.IndexOf('#');
        if (hashIndex < 0)
            return await ResolveDirectSessionIdAsync(trimmed, cancellationToken);

        var wsId = trimmed[..hashIndex].Trim();
        var subPath = trimmed[(hashIndex + 1)..].Trim();

        // Support '<workspaceFolderPath>#<subPath>' (including bare CWD folder names and parent paths containing '#')
        int lastHash = trimmed.LastIndexOf('#');
        if (lastHash > 0)
        {
            var folderBase = trimmed[..lastHash].Trim();
            var folderSub = trimmed[(lastHash + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(folderSub) && TryExtractWorkspaceDirectory(folderBase, out var folderWsId, out var folderParentDir))
            {
                await repository.ListWorkspacesAsync(folderParentDir, includeAll: false, cancellationToken);
                wsId = folderWsId;
                subPath = folderSub;
            }
        }

        if (string.IsNullOrWhiteSpace(wsId) || string.IsNullOrWhiteSpace(subPath))
            return AddressErrors.InvalidAddress(address);

        if (wsId.StartsWith("Session_", StringComparison.Ordinal))
        {
            var sessionLookup = await repository.FindSessionAsync(wsId, cancellationToken);
            if (sessionLookup is null) return SessionErrors.NotFound(wsId);
            return ResolveSessionSubPath(sessionLookup.Session, sessionLookup.StorageDirectory, subPath, address);
        }

        return AddressErrors.InvalidAddress(address);
    }

    private static bool IsDirectWorkspaceIdPrefix(string id) =>
        id.StartsWith("Session_", StringComparison.Ordinal);

    private bool TryExtractWorkspaceDirectory(string candidatePath, out string workspaceId, out string parentDirectory)
    {
        workspaceId = string.Empty;
        parentDirectory = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            var cleaned = candidatePath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(cleaned))
                return false;

            var fullPath = workingDirectoryProvider.NormalizeDirectoryPath(cleaned);

            if (!workingDirectoryProvider.DirectoryExists(fullPath))
                return false;

            var dirName = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(dirName) || !IsDirectWorkspaceIdPrefix(dirName))
                return false;

            var dbPath = Path.Combine(fullPath, $"{dirName}.db");
            if (!workingDirectoryProvider.FileExists(dbPath))
                return false;

            var parent = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrWhiteSpace(parent))
                return false;

            workspaceId = dirName;
            parentDirectory = parent;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<Result<ResolvedEntity>> ResolveDirectSessionIdAsync(string id, CancellationToken cancellationToken)
    {
        if (id.StartsWith("Session_", StringComparison.Ordinal))
        {
            var s = await repository.FindSessionAsync(id, cancellationToken);
            return s is null
                ? SessionErrors.NotFound(id)
                : new ResolvedEntity("session", s.Session.Id, s.Session.Id, s.StorageDirectory, Session: s.Session);
        }

        return AddressErrors.InvalidAddress(id);
    }

    private static Result<ResolvedEntity> ResolveSessionSubPath(StudySession session, string storageDir, string subPath, string fullAddress)
    {
        if (ComponentPathRegex().Match(subPath) is { Success: true } compMatch &&
            int.TryParse(compMatch.Groups["c"].Value, out int compIdx))
        {
            var comp = session.Components.FirstOrDefault(c => c.Index == compIdx);
            if (comp is not null)
                return new ResolvedEntity("component", comp.Id, session.Id, storageDir, Session: session, Component: comp, Quiz: comp.Quiz);
        }

        if (BlockPathRegex().Match(subPath) is { Success: true } blockMatch &&
            int.TryParse(blockMatch.Groups["c"].Value, out int bcIdx) &&
            int.TryParse(blockMatch.Groups["b"].Value, out int bIdx))
        {
            var comp = session.Components.FirstOrDefault(c => c.Index == bcIdx);
            if (comp is null || comp.Kind != ComponentKind.Article) return AddressErrors.NotFound(fullAddress);
            var block = comp.ArticleBlocks.FirstOrDefault(b => b.Index == bIdx);
            return block is null
                ? AddressErrors.NotFound(fullAddress)
                : new ResolvedEntity("articleBlock", block.Id, session.Id, storageDir, Session: session, Component: comp, ArticleBlock: block);
        }

        if (ComponentQuestionPathRegex().Match(subPath) is { Success: true } qMatch &&
            int.TryParse(qMatch.Groups["c"].Value, out int qcIdx) &&
            int.TryParse(qMatch.Groups["q"].Value, out int qIdx))
        {
            var comp = session.Components.FirstOrDefault(c => c.Index == qcIdx);
            if (comp is null || comp.Kind != ComponentKind.Quiz || comp.Quiz is null) return AddressErrors.NotFound(fullAddress);
            var question = comp.Quiz.Questions.FirstOrDefault(q => q.Index == qIdx);
            return question is null
                ? AddressErrors.NotFound(fullAddress)
                : new ResolvedEntity("question", question.Id, session.Id, storageDir, Session: session, Component: comp, Quiz: comp.Quiz, Question: question);
        }

        // Ref slug lookup across session components, blocks, and questions
        var refNorm = subPath.ToLowerInvariant();
        foreach (var comp in session.Components)
        {
            if (string.Equals(comp.RefKey, refNorm, StringComparison.Ordinal))
                return new ResolvedEntity("component", comp.Id, session.Id, storageDir, Session: session, Component: comp, Quiz: comp.Quiz);

            foreach (var block in comp.ArticleBlocks)
            {
                if (string.Equals(block.RefKey, refNorm, StringComparison.Ordinal))
                    return new ResolvedEntity("articleBlock", block.Id, session.Id, storageDir, Session: session, Component: comp, ArticleBlock: block);
            }

            if (comp.Quiz is not null)
            {
                foreach (var question in comp.Quiz.Questions)
                {
                    if (string.Equals(question.RefKey, refNorm, StringComparison.Ordinal))
                        return new ResolvedEntity("question", question.Id, session.Id, storageDir, Session: session, Component: comp, Quiz: comp.Quiz, Question: question);
                }
            }
        }

        return AddressErrors.NotFound(fullAddress);
    }
}
