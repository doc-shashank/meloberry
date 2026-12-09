using System.Collections.Concurrent;
using System.Text.Json;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Drafting;

public sealed class JsonDraftRepository : IDraftRepository
{
    public const string DraftRelativePath = ".meloberry/draft.json";
    public const string LegacyDraftRelativePath = ".meloberry/pc-draft.json";

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.LenientCamelCase;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(PathComparer);

    public async Task<WorkspaceDraft> LoadOrCreateDefaultAsync(
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        var normWs = NormalizeWorkspacePath(workspaceDirectory);
        var gate = _locks.GetOrAdd(normWs, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var draftPath = Path.Combine(normWs, DraftRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var legacyPath = Path.Combine(normWs, LegacyDraftRelativePath.Replace('/', Path.DirectorySeparatorChar));

            string? pathToRead = File.Exists(draftPath)
                ? draftPath
                : (File.Exists(legacyPath) ? legacyPath : null);

            if (pathToRead is null)
                return WorkspaceDraft.CreateDefault(normWs);

            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    var raw = (await File.ReadAllTextAsync(pathToRead, cancellationToken)).TrimStart('\uFEFF');
                    if (string.IsNullOrWhiteSpace(raw))
                        return WorkspaceDraft.CreateDefault(normWs);

                    var snapshot = JsonSerializer.Deserialize<WorkspaceDraftSnapshot>(raw, JsonOptions);
                    return snapshot is null
                        ? WorkspaceDraft.CreateDefault(normWs)
                        : WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: normWs);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (JsonException)
                {
                    return WorkspaceDraft.CreateDefault(normWs);
                }
                catch (IOException) when (attempt < 3)
                {
                    await Task.Delay(25, cancellationToken);
                }
            }

            return WorkspaceDraft.CreateDefault(normWs);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SaveAsync(
        string workspaceDirectory,
        WorkspaceDraft draft,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var normWs = NormalizeWorkspacePath(workspaceDirectory);
        var gate = _locks.GetOrAdd(normWs, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var targetPath = Path.Combine(normWs, DraftRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var snapshot = draft.ToSnapshot() with { WorkingDirectory = normWs };
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            await AtomicFileWriter.WriteUtf8Async(targetPath, json, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private static string NormalizeWorkspacePath(string workspaceDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory.Trim()));
}
