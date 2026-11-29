using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Drafts;

namespace Meloberry.Infrastructure.Persistence;

public sealed class JsonDraftRepository : IDraftRepository
{
    public const string DraftRelativePath = ".meloberry/draft.json";
    public const string LegacyDraftRelativePath = ".meloberry/pc-draft.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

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
            var draftPath = Path.Combine(normWs, ".meloberry", "draft.json");
            var legacyPath = Path.Combine(normWs, ".meloberry", "pc-draft.json");

            string? pathToRead = File.Exists(draftPath)
                ? draftPath
                : (File.Exists(legacyPath) ? legacyPath : null);

            if (pathToRead is null)
                return WorkspaceDraft.CreateDefault(normWs);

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
            catch
            {
                return WorkspaceDraft.CreateDefault(normWs);
            }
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
            var dir = Path.Combine(normWs, ".meloberry");
            Directory.CreateDirectory(dir);

            var targetPath = Path.Combine(dir, "draft.json");
            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

            var snapshot = draft.ToSnapshot() with { WorkingDirectory = normWs };
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);

            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(json);
                await writer.FlushAsync(cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            gate.Release();
        }
    }

    private static string NormalizeWorkspacePath(string workspaceDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory.Trim()));
}
