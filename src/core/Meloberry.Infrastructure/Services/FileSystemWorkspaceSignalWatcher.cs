using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.Services;

public sealed class FileSystemWorkspaceSignalWatcher : IWorkspaceSignalWatcher
{
    private const int MaxSeenSignalIds = 512;
    private const int AssetDebounceMs = 250;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly HashSet<string> WatchedAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg"
    };

    private readonly IWorkspaceEventBus _eventBus;
    private readonly int _debounceMs;
    private readonly object _gate = new();
    private readonly HashSet<string> _seenSignalIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _seenSignalOrder = new();
    private readonly HashSet<string> _pendingAssetPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _recentSignalAssets = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private Timer? _assetDebounceTimer;
    private IDisposable? _guiEchoSubscription;
    private string? _watchedDirectory;
    private string? _eventsFilePath;
    private string? _draftFilePath;
    private string? _assetsDirectoryPath;
    private long _lastEventsOffset;
    private string? _lastEventsFingerprint;
    private string? _lastDraftHash;
    private string? _lastSeenBuildKey;
    private bool _pendingSignalCheck;
    private bool _pendingDraftCheck;
    private bool _disposed;

    [ActivatorUtilitiesConstructor]
    public FileSystemWorkspaceSignalWatcher(IWorkspaceEventBus eventBus)
        : this(eventBus, debounceMs: 45)
    {
    }

    public FileSystemWorkspaceSignalWatcher(IWorkspaceEventBus eventBus, int debounceMs)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        _eventBus = eventBus;
        _debounceMs = Math.Clamp(debounceMs, 20, 2000);
    }

    public string? WatchedDirectory
    {
        get
        {
            lock (_gate) return _watchedDirectory;
        }
    }

    public void Watch(string workspaceDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDirectory);
        var fullWs = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory.Trim()));
        Directory.CreateDirectory(fullWs);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (string.Equals(_watchedDirectory, fullWs, PathComparison) && _watcher is not null)
                return;

            StopCoreLocked();

            _watchedDirectory = fullWs;
            _eventsFilePath = FileBuildSignalWriter.ResolveEventsFilePath(fullWs);
            _draftFilePath = Path.Combine(fullWs, ".meloberry", "draft.json");
            _assetsDirectoryPath = Path.Combine(fullWs, "assets");
            _pendingSignalCheck = false;
            _pendingDraftCheck = false;
            _lastEventsOffset = 0;
            _lastEventsFingerprint = null;

            // EOF seeding: record existing event IDs & byte offset without emitting prior entries.
            if (File.Exists(_eventsFilePath))
            {
                SeedExistingEventsLocked(_eventsFilePath);
            }

            _lastDraftHash = TryComputeFileHash(_draftFilePath);

            _guiEchoSubscription = _eventBus.SubscribeDraftUpdated(evt =>
            {
                if (!string.Equals(evt.Source, "gui", StringComparison.OrdinalIgnoreCase))
                    return;

                lock (_gate)
                {
                    if (_disposed || _watchedDirectory is null || _draftFilePath is null)
                        return;
                    if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(evt.WorkspacePath)), _watchedDirectory, PathComparison))
                        return;

                    var latestHash = TryComputeFileHash(_draftFilePath);
                    if (!string.IsNullOrWhiteSpace(latestHash))
                        _lastDraftHash = latestHash;
                }
            });

            _debounceTimer = new Timer(_ => FlushPendingChanges(), null, Timeout.Infinite, Timeout.Infinite);
            _assetDebounceTimer = new Timer(_ => FlushPendingAssets(), null, Timeout.Infinite, Timeout.Infinite);

            var watcher = new FileSystemWatcher(fullWs)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size,
                InternalBufferSize = 32768
            };
            watcher.Created += OnFileChanged;
            watcher.Changed += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileRenamed;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopCoreLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopCoreLocked();
        }
    }

    private void StopCoreLocked()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnFileChanged;
            _watcher.Changed -= OnFileChanged;
            _watcher.Deleted -= OnFileChanged;
            _watcher.Renamed -= OnFileRenamed;
            _watcher.Dispose();
            _watcher = null;
        }

        if (_guiEchoSubscription is not null)
        {
            _guiEchoSubscription.Dispose();
            _guiEchoSubscription = null;
        }

        if (_debounceTimer is not null)
        {
            _debounceTimer.Dispose();
            _debounceTimer = null;
        }

        if (_assetDebounceTimer is not null)
        {
            _assetDebounceTimer.Dispose();
            _assetDebounceTimer = null;
        }

        _watchedDirectory = null;
        _eventsFilePath = null;
        _draftFilePath = null;
        _assetsDirectoryPath = null;
        _lastEventsOffset = 0;
        _lastEventsFingerprint = null;
        _lastDraftHash = null;
        _lastSeenBuildKey = null;
        _pendingSignalCheck = false;
        _pendingDraftCheck = false;
        _seenSignalIds.Clear();
        _seenSignalOrder.Clear();
        _pendingAssetPaths.Clear();
        _recentSignalAssets.Clear();
    }

    private void SeedExistingEventsLocked(string eventsPath)
    {
        try
        {
            using var fs = new FileStream(eventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _lastEventsFingerprint = ReadPrefixFingerprint(fs);
            fs.Seek(0, SeekOrigin.Begin);
            _lastEventsOffset = fs.Length;
            using var reader = new StreamReader(fs, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var entry = JsonSerializer.Deserialize<FileBuildSignalWriter.WorkspaceEventLogEntry>(line, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
                    if (entry is null) continue;
                    if (!string.IsNullOrWhiteSpace(entry.Id))
                        RememberSignalIdLocked(entry.Id);
                    if (string.Equals(entry.Event, "webapp_built", StringComparison.OrdinalIgnoreCase))
                    {
                        var key = !string.IsNullOrWhiteSpace(entry.Id) ? entry.Id : entry.Timestamp;
                        if (!string.IsNullOrWhiteSpace(key))
                            _lastSeenBuildKey = key;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
            _lastEventsOffset = 0;
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) =>
        ConsiderPath(e.FullPath);

    private void OnFileRenamed(object sender, RenamedEventArgs e) =>
        ConsiderPath(e.FullPath);

    private void ConsiderPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null)
                return;

            string normalized;
            try
            {
                normalized = Path.GetFullPath(fullPath);
            }
            catch
            {
                return;
            }

            if (_eventsFilePath is not null && string.Equals(normalized, _eventsFilePath, PathComparison))
            {
                _pendingSignalCheck = true;
                try { _debounceTimer?.Change(_debounceMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
                return;
            }

            if (_draftFilePath is not null && string.Equals(normalized, _draftFilePath, PathComparison))
            {
                _pendingDraftCheck = true;
                try { _debounceTimer?.Change(_debounceMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
                return;
            }

            if (_assetsDirectoryPath is not null && IsWatchedAssetFile(normalized, _assetsDirectoryPath))
            {
                var relPath = Path.GetRelativePath(_watchedDirectory, normalized).Replace('\\', '/');
                _pendingAssetPaths.Add(relPath);
                try { _assetDebounceTimer?.Change(AssetDebounceMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }
    }

    private static bool IsWatchedAssetFile(string normalizedFullPath, string assetsDirectoryPath)
    {
        var prefix = assetsDirectoryPath.EndsWith(Path.DirectorySeparatorChar)
            ? assetsDirectoryPath
            : assetsDirectoryPath + Path.DirectorySeparatorChar;
        if (!normalizedFullPath.StartsWith(prefix, PathComparison))
            return false;

        if (normalizedFullPath.EndsWith(".masks.json", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(normalizedFullPath);
        return !string.IsNullOrWhiteSpace(ext) && WatchedAssetExtensions.Contains(ext);
    }

    private void FlushPendingChanges()
    {
        string? watchedDir;
        string? eventsPath;
        string? draftPath;
        bool checkSignal;
        bool checkDraft;
        long startOffset;
        string? expectedFingerprint;

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null)
                return;

            watchedDir = _watchedDirectory;
            eventsPath = _eventsFilePath;
            draftPath = _draftFilePath;
            checkSignal = _pendingSignalCheck;
            checkDraft = _pendingDraftCheck;
            startOffset = _lastEventsOffset;
            expectedFingerprint = _lastEventsFingerprint;
            _pendingSignalCheck = false;
            _pendingDraftCheck = false;
        }

        if (!checkSignal && !checkDraft)
            return;

        var draftEvents = new List<DraftUpdatedEvent>();
        var webAppEvents = new List<WebAppBuiltEvent>();
        var assetEvents = new List<WorkspaceAssetsUpdatedEvent>();
        bool draftHandledBySignal = false;

        if ((checkSignal || checkDraft) && eventsPath is not null && File.Exists(eventsPath))
        {
            var (newLines, nextOffset, nextFingerprint) = TryReadAppendedLinesWithRetry(eventsPath, startOffset, expectedFingerprint);
            lock (_gate)
            {
                if (_disposed || !string.Equals(_watchedDirectory, watchedDir, PathComparison))
                    return;
                _lastEventsOffset = nextOffset;
                _lastEventsFingerprint = nextFingerprint;
            }

            if (newLines.Count > 0)
            {
                var currentDraftHash = draftPath is not null ? TryComputeFileHash(draftPath) : null;

                foreach (var line in newLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    FileBuildSignalWriter.WorkspaceEventLogEntry? entry;
                    try
                    {
                        entry = JsonSerializer.Deserialize<FileBuildSignalWriter.WorkspaceEventLogEntry>(line, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
                    }
                    catch
                    {
                        continue;
                    }

                    if (entry is null) continue;

                    bool isNewSignal;
                    lock (_gate)
                    {
                        if (_disposed || !string.Equals(_watchedDirectory, watchedDir, PathComparison))
                            return;
                        isNewSignal = string.IsNullOrWhiteSpace(entry.Id) || RememberSignalIdLocked(entry.Id);
                    }

                    if (!isNewSignal) continue;

                    if (string.Equals(entry.Source, "gui", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isGuiDraftUpdate = string.Equals(entry.Event, "draft_updated", StringComparison.OrdinalIgnoreCase);
                        lock (_gate)
                        {
                            if (isGuiDraftUpdate && currentDraftHash is not null)
                                _lastDraftHash = currentDraftHash;
                            if (string.Equals(entry.Event, "webapp_built", StringComparison.OrdinalIgnoreCase))
                            {
                                var suppressedKey = !string.IsNullOrWhiteSpace(entry.Id) ? entry.Id : entry.Timestamp;
                                if (!string.IsNullOrWhiteSpace(suppressedKey))
                                    _lastSeenBuildKey = suppressedKey;
                            }
                            if (string.Equals(entry.Event, "assets_updated", StringComparison.OrdinalIgnoreCase) && entry.ChangedAssets is { Count: > 0 })
                            {
                                RecordSignalAssetsLocked(entry.ChangedAssets);
                            }
                        }
                        if (isGuiDraftUpdate)
                            draftHandledBySignal = true;
                        continue;
                    }

                    if (string.Equals(entry.Event, "draft_updated", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_gate)
                        {
                            if (currentDraftHash is not null)
                                _lastDraftHash = currentDraftHash;
                        }
                        draftHandledBySignal = true;

                        draftEvents.Add(new DraftUpdatedEvent(
                            WorkspacePath: string.IsNullOrWhiteSpace(entry.WorkspacePath) ? watchedDir : entry.WorkspacePath,
                            Op: string.IsNullOrWhiteSpace(entry.Op) ? "external" : entry.Op,
                            Summary: string.IsNullOrWhiteSpace(entry.Summary) ? "Workspace draft updated externally." : entry.Summary,
                            TargetComponentId: string.IsNullOrWhiteSpace(entry.TargetComponentId) ? null : entry.TargetComponentId,
                            TargetSpecId: string.IsNullOrWhiteSpace(entry.TargetSpecId) ? null : entry.TargetSpecId,
                            Source: string.IsNullOrWhiteSpace(entry.Source) ? "external" : entry.Source,
                            SignalPath: eventsPath));
                    }
                    else if (string.Equals(entry.Event, "webapp_built", StringComparison.OrdinalIgnoreCase))
                    {
                        var buildKey = !string.IsNullOrWhiteSpace(entry.Id) ? entry.Id : entry.Timestamp;
                        bool shouldPublishBuild = true;
                        if (!string.IsNullOrWhiteSpace(buildKey))
                        {
                            lock (_gate)
                            {
                                if (string.Equals(_lastSeenBuildKey, buildKey, StringComparison.Ordinal))
                                    shouldPublishBuild = false;
                                else
                                    _lastSeenBuildKey = buildKey;
                            }
                        }

                        if (shouldPublishBuild)
                        {
                            webAppEvents.Add(new WebAppBuiltEvent(
                                WorkspaceId: entry.WorkspaceId ?? string.Empty,
                                StorageDirectory: watchedDir,
                                WebOutputDirectory: entry.WebOutputPath ?? string.Empty,
                                Title: string.IsNullOrWhiteSpace(entry.Title) ? (entry.WorkspaceId ?? "WebApp") : entry.Title,
                                SignalPath: eventsPath,
                                Source: string.IsNullOrWhiteSpace(entry.Source) ? "external" : entry.Source));
                        }
                    }
                    else if (string.Equals(entry.Event, "assets_updated", StringComparison.OrdinalIgnoreCase))
                    {
                        var changed = entry.ChangedAssets ?? [];
                        if (changed.Count > 0)
                        {
                            lock (_gate)
                            {
                                RecordSignalAssetsLocked(changed);
                            }

                            assetEvents.Add(new WorkspaceAssetsUpdatedEvent(
                                WorkspacePath: string.IsNullOrWhiteSpace(entry.WorkspacePath) ? watchedDir : entry.WorkspacePath,
                                ChangedRelativePaths: changed,
                                Source: string.IsNullOrWhiteSpace(entry.Source) ? "external" : entry.Source));
                        }
                    }
                }
            }
        }

        if (checkDraft && !draftHandledBySignal && draftPath is not null && File.Exists(draftPath))
        {
            var nextHash = TryComputeFileHash(draftPath);
            if (!string.IsNullOrWhiteSpace(nextHash))
            {
                bool changed = false;
                lock (_gate)
                {
                    if (!_disposed && string.Equals(_watchedDirectory, watchedDir, PathComparison) &&
                        !string.Equals(_lastDraftHash, nextHash, StringComparison.Ordinal))
                    {
                        _lastDraftHash = nextHash;
                        changed = true;
                    }
                }

                if (changed)
                {
                    draftEvents.Add(new DraftUpdatedEvent(
                        WorkspacePath: watchedDir,
                        Op: "external-file",
                        Summary: "Detected external update to .meloberry/draft.json.",
                        Source: "external-file",
                        SignalPath: draftPath));
                }
            }
        }

        foreach (var evt in draftEvents)
            _eventBus.PublishDraftUpdated(evt);

        foreach (var evt in webAppEvents)
            _eventBus.PublishWebAppBuilt(evt);

        foreach (var evt in assetEvents)
            _eventBus.PublishAssetsUpdated(evt);
    }

    private void FlushPendingAssets()
    {
        string? watchedDir;
        List<string> pathsToPublish;
        var now = DateTime.UtcNow;

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null || _pendingAssetPaths.Count == 0)
                return;

            watchedDir = _watchedDirectory;

            // Prune stale dedup entries older than 2 seconds
            var expired = _recentSignalAssets
                .Where(kv => (now - kv.Value).TotalMilliseconds > 2000)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in expired)
                _recentSignalAssets.Remove(k);

            pathsToPublish = _pendingAssetPaths
                .Where(p => !_recentSignalAssets.ContainsKey(p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _pendingAssetPaths.Clear();
        }

        if (pathsToPublish.Count > 0)
        {
            _eventBus.PublishAssetsUpdated(new WorkspaceAssetsUpdatedEvent(
                WorkspacePath: watchedDir,
                ChangedRelativePaths: pathsToPublish,
                Source: "filesystem"));
        }
    }

    private void RecordSignalAssetsLocked(IReadOnlyList<string> changedAssets)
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

    private bool RememberSignalIdLocked(string signalId)
    {
        if (!_seenSignalIds.Add(signalId))
            return false;

        _seenSignalOrder.Enqueue(signalId);
        while (_seenSignalOrder.Count > MaxSeenSignalIds)
        {
            var oldest = _seenSignalOrder.Dequeue();
            _seenSignalIds.Remove(oldest);
        }

        return true;
    }

    private static string? ReadPrefixFingerprint(FileStream fs)
    {
        if (fs.Length <= 0)
            return null;
        int len = (int)Math.Min(fs.Length, 256);
        var prefix = new byte[len];
        fs.Seek(0, SeekOrigin.Begin);
        int read = 0;
        while (read < len)
        {
            int n = fs.Read(prefix, read, len - read);
            if (n <= 0) break;
            read += n;
        }
        return read > 0 ? Convert.ToHexString(SHA256.HashData(prefix.AsSpan(0, read))) : null;
    }

    private static (List<string> Lines, long NextOffset, string? Fingerprint) TryReadAppendedLinesWithRetry(
        string path,
        long startOffset,
        string? expectedFingerprint)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var currentFingerprint = ReadPrefixFingerprint(fs);
                bool rewritten = startOffset > fs.Length ||
                                 (startOffset > 0 && expectedFingerprint is not null &&
                                  !string.Equals(currentFingerprint, expectedFingerprint, StringComparison.Ordinal));
                long effectiveStart = rewritten ? 0 : startOffset;
                long toRead = fs.Length - effectiveStart;
                if (toRead <= 0)
                    return ([], effectiveStart, currentFingerprint);

                fs.Seek(effectiveStart, SeekOrigin.Begin);
                var buf = new byte[toRead];
                int totalRead = 0;
                while (totalRead < buf.Length)
                {
                    int n = fs.Read(buf, totalRead, buf.Length - totalRead);
                    if (n <= 0) break;
                    totalRead += n;
                }

                int lastNewline = Array.LastIndexOf(buf, (byte)'\n', totalRead - 1);
                if (lastNewline < 0)
                    return ([], effectiveStart, currentFingerprint);

                var text = Encoding.UTF8.GetString(buf, 0, lastNewline + 1);
                var lines = new List<string>();
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.TrimEnd('\r');
                    if (!string.IsNullOrWhiteSpace(line))
                        lines.Add(line);
                }

                return (lines, effectiveStart + lastNewline + 1, currentFingerprint);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return ([], startOffset, expectedFingerprint);
            }
        }
        return ([], startOffset, expectedFingerprint);
    }

    private static string? TryComputeFileHash(string path)
    {
        if (!File.Exists(path))
            return null;

        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var hash = SHA256.HashData(fs);
                return Convert.ToHexString(hash);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }
}
