using System.Collections.Concurrent;
using System.Text.Json;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Drafting;

public sealed class JsonDraftRepository(IChainTransactionManager? transactionManager = null) : IDraftRepository
{
    public const string DraftRelativePath = ".meloberry/draft.json";

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.StrictCamelCase;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(PathComparer);

    public async Task<Result<WorkspaceDraft>> LoadOrCreateDefaultAsync(
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        var normWs = NormalizeWorkspacePath(workspaceDirectory);
        var gate = _locks.GetOrAdd(normWs, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var draftPath = Path.Combine(normWs, DraftRelativePath.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(draftPath))
                return WorkspaceDraft.CreateDefault(normWs);

            IOException? lastIoException = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    var raw = (await File.ReadAllTextAsync(draftPath, cancellationToken)).TrimStart('\uFEFF');
                    if (string.IsNullOrWhiteSpace(raw))
                        return DraftErrors.CorruptFile(draftPath, "Draft file is empty.");

                    var snapshot = JsonSerializer.Deserialize<WorkspaceDraftSnapshot>(raw, JsonOptions);
                    if (snapshot is null)
                        return DraftErrors.CorruptFile(draftPath, "Draft JSON deserialized to null.");

                    return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: normWs);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (JsonException ex)
                {
                    return DraftErrors.CorruptFile(draftPath, ex.Message);
                }
                catch (IOException ex)
                {
                    lastIoException = ex;
                    if (attempt < 3)
                        await Task.Delay(25, cancellationToken);
                }
            }

            return DraftErrors.IoError(draftPath, lastIoException?.Message ?? "File could not be read after retries.");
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
            transactionManager?.NotifyWorkspaceMutating(normWs);
            transactionManager?.BackupFileForRollback(targetPath);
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
