namespace Meloberry.Infrastructure.LiveSync;

/// <summary>
/// Filters watched image/sidecar paths under <c>assets/</c>, debounces bursts,
/// and suppresses filesystem duplicates recently announced via <c>.meloberry/events.jsonl</c>.
/// </summary>
internal sealed class AssetDirectoryChangeTracker
{
    private static readonly TimeSpan SignalSuppressionWindow = TimeSpan.FromMilliseconds(2000);

    private static readonly HashSet<string> WatchedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg"
    };

    private readonly StringComparison _pathComparison;
    private readonly HashSet<string> _pendingAssetPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _recentSignalAssets = new(StringComparer.OrdinalIgnoreCase);

    public AssetDirectoryChangeTracker(StringComparison pathComparison)
    {
        _pathComparison = pathComparison;
    }

    public void Reset()
    {
        _pendingAssetPaths.Clear();
        _recentSignalAssets.Clear();
    }

    public bool IsWatchedAssetFile(string normalizedFullPath, string assetsDirectoryPath)
    {
        var prefix = assetsDirectoryPath.EndsWith(Path.DirectorySeparatorChar)
            ? assetsDirectoryPath
            : assetsDirectoryPath + Path.DirectorySeparatorChar;
        if (!normalizedFullPath.StartsWith(prefix, _pathComparison))
            return false;

        if (normalizedFullPath.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(normalizedFullPath);
        return !string.IsNullOrWhiteSpace(ext) && WatchedExtensions.Contains(ext);
    }

    public void QueuePath(string watchedDirectory, string normalizedFullPath)
    {
        var relPath = Path.GetRelativePath(watchedDirectory, normalizedFullPath).Replace('\\', '/');
        _pendingAssetPaths.Add(relPath);
    }

    public void RecordSignaledAssets(IReadOnlyList<string> changedAssets)
    {
        var now = DateTime.UtcNow;
        foreach (var asset in changedAssets)
        {
            if (string.IsNullOrWhiteSpace(asset)) continue;
            var normalized = asset.Replace('\\', '/').Trim();
            _recentSignalAssets[normalized] = now;
            _pendingAssetPaths.Remove(normalized);
        }
    }

    public List<string> DrainPendingPaths()
    {
        if (_pendingAssetPaths.Count == 0)
            return [];

        var now = DateTime.UtcNow;
        var expired = _recentSignalAssets
            .Where(kv => (now - kv.Value) > SignalSuppressionWindow)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in expired)
            _recentSignalAssets.Remove(key);

        var pathsToPublish = _pendingAssetPaths
            .Where(p => !_recentSignalAssets.ContainsKey(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _pendingAssetPaths.Clear();
        return pathsToPublish;
    }
}
