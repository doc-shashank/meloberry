using Meloberry.Application.LiveSync;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.LiveSync;

public sealed class FileSystemWorkspaceSignalWatcher : IWorkspaceSignalWatcher
{
    private const int AssetDebounceMs = 250;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IWorkspaceEventBus _eventBus;
    private readonly int _debounceMs;
    private readonly object _gate = new();
    private readonly WorkspaceEventLogTailer _eventLogTailer = new();
    private readonly DraftFileChangeDetector _draftDetector = new();
    private readonly AssetDirectoryChangeTracker _assetTracker = new(PathComparison);

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private Timer? _assetDebounceTimer;
    private IDisposable? _guiEchoSubscription;
    private CancellationTokenSource? _watchCts;
    private string? _watchedDirectory;
    private string? _eventsFilePath;
    private string? _draftFilePath;
    private string? _assetsDirectoryPath;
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

            var watchCts = new CancellationTokenSource();
            _watchCts = watchCts;
            _watchedDirectory = fullWs;
            _eventsFilePath = FileBuildSignalWriter.ResolveEventsFilePath(fullWs);
            _draftFilePath = Path.Combine(fullWs, ".meloberry", "draft.json");
            _assetsDirectoryPath = Path.Combine(fullWs, "assets");
            _pendingSignalCheck = false;
            _pendingDraftCheck = false;

            _eventLogTailer.SeedFromExistingFile(_eventsFilePath);
            _draftDetector.SeedFromDisk(_draftFilePath, watchCts.Token);

            _guiEchoSubscription = _eventBus.SubscribeDraftUpdated(OnGuiDraftUpdated);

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

    private void OnGuiDraftUpdated(DraftUpdatedEvent evt)
    {
        if (!string.Equals(evt.Source, "gui", StringComparison.OrdinalIgnoreCase))
            return;

        string? draftPath;
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null || _draftFilePath is null || _watchCts is null)
                return;
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(evt.WorkspacePath)), _watchedDirectory, PathComparison))
                return;

            draftPath = _draftFilePath;
            token = _watchCts.Token;
        }

        var latestHash = DraftFileChangeDetector.ComputeHashWithRetry(draftPath, token);
        lock (_gate)
        {
            if (!_disposed && string.Equals(_draftFilePath, draftPath, PathComparison))
                _draftDetector.UpdateLastKnownHash(latestHash);
        }
    }

    private void StopCoreLocked()
    {
        try { _watchCts?.Cancel(); } catch (ObjectDisposedException) { }
        _watchCts = null;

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

        _guiEchoSubscription?.Dispose();
        _guiEchoSubscription = null;

        _debounceTimer?.Dispose();
        _debounceTimer = null;

        _assetDebounceTimer?.Dispose();
        _assetDebounceTimer = null;

        _watchedDirectory = null;
        _eventsFilePath = null;
        _draftFilePath = null;
        _assetsDirectoryPath = null;
        _pendingSignalCheck = false;
        _pendingDraftCheck = false;
        _eventLogTailer.Reset();
        _draftDetector.Reset();
        _assetTracker.Reset();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) => ConsiderPath(e.FullPath);

    private void OnFileRenamed(object sender, RenamedEventArgs e) => ConsiderPath(e.FullPath);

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

            if (_assetsDirectoryPath is not null && _assetTracker.IsWatchedAssetFile(normalized, _assetsDirectoryPath))
            {
                _assetTracker.QueuePath(_watchedDirectory, normalized);
                try { _assetDebounceTimer?.Change(AssetDebounceMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void FlushPendingChanges()
    {
        string? watchedDir;
        string? eventsPath;
        string? draftPath;
        bool checkSignal;
        bool checkDraft;
        EventLogReadSnapshot readSnapshot;
        CancellationToken token;

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null || _watchCts is null)
                return;

            watchedDir = _watchedDirectory;
            eventsPath = _eventsFilePath;
            draftPath = _draftFilePath;
            checkSignal = _pendingSignalCheck;
            checkDraft = _pendingDraftCheck;
            readSnapshot = _eventLogTailer.CaptureSnapshot();
            token = _watchCts.Token;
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
            var batch = WorkspaceEventLogTailer.ReadAppendedLinesWithRetry(eventsPath, readSnapshot, token);
            string? currentDraftHash = batch.Lines.Count > 0 && draftPath is not null
                ? DraftFileChangeDetector.ComputeHashWithRetry(draftPath, token)
                : null;

            lock (_gate)
            {
                if (_disposed || !string.Equals(_watchedDirectory, watchedDir, PathComparison))
                    return;

                _eventLogTailer.CommitReadCursor(batch.NextOffset, batch.NextFingerprint);
                if (batch.Lines.Count > 0)
                {
                    var outcome = _eventLogTailer.ProcessLines(batch.Lines, watchedDir, eventsPath);
                    draftHandledBySignal = outcome.SawDraftSignal;
                    if (outcome.SawDraftSignal)
                        _draftDetector.UpdateLastKnownHash(currentDraftHash);
                    if (outcome.SignaledAssets.Count > 0)
                        _assetTracker.RecordSignaledAssets(outcome.SignaledAssets);

                    draftEvents.AddRange(outcome.DraftEvents);
                    webAppEvents.AddRange(outcome.WebAppEvents);
                    assetEvents.AddRange(outcome.AssetEvents);
                }
            }
        }

        if (checkDraft && !draftHandledBySignal && draftPath is not null && File.Exists(draftPath))
        {
            var nextHash = DraftFileChangeDetector.ComputeHashWithRetry(draftPath, token);
            bool changed = false;
            lock (_gate)
            {
                if (!_disposed && string.Equals(_watchedDirectory, watchedDir, PathComparison))
                    changed = _draftDetector.TryAcceptChangedHash(nextHash);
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

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null)
                return;

            watchedDir = _watchedDirectory;
            pathsToPublish = _assetTracker.DrainPendingPaths();
        }

        if (pathsToPublish.Count > 0)
        {
            _eventBus.PublishAssetsUpdated(new WorkspaceAssetsUpdatedEvent(
                WorkspacePath: watchedDir,
                ChangedRelativePaths: pathsToPublish,
                Source: "filesystem"));
        }
    }
}
