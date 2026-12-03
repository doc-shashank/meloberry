using System.Security.Cryptography;
using Meloberry.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.Services;

public sealed class FileSystemWorkspaceSignalWatcher : IWorkspaceSignalWatcher
{
    private const int MaxSeenSignalIds = 256;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IWorkspaceEventBus _eventBus;
    private readonly int _debounceMs;
    private readonly object _gate = new();
    private readonly HashSet<string> _seenSignalIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _seenSignalOrder = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private IDisposable? _guiEchoSubscription;
    private string? _watchedDirectory;
    private string? _signalFilePath;
    private string? _draftFilePath;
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
            _signalFilePath = Path.Combine(fullWs, FileBuildSignalWriter.SignalFileName);
            _draftFilePath = Path.Combine(fullWs, ".meloberry", "draft.json");
            _pendingSignalCheck = false;
            _pendingDraftCheck = false;

            // Seed initial state so pre-existing files do not trigger stale startup events.
            if (File.Exists(_signalFilePath))
            {
                var initialSignal = TryReadTextWithRetry(_signalFilePath);
                if (!string.IsNullOrWhiteSpace(initialSignal))
                {
                    var fields = ParseKeyValueLines(initialSignal);
                    if (fields.TryGetValue("id", out var existingId) && !string.IsNullOrWhiteSpace(existingId))
                        RememberSignalIdLocked(existingId);

                    fields.TryGetValue("event", out var initEvent);
                    var initBuildKey = TryExtractBuildKey(
                        fields,
                        string.Equals(initEvent, "webapp_built", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(initBuildKey))
                        _lastSeenBuildKey = initBuildKey;
                }
            }

            _lastDraftHash = TryComputeFileHash(_draftFilePath);

            _guiEchoSubscription = _eventBus.SubscribeDraftUpdated(evt =>
            {
                if (!string.Equals(evt.Source, "gui", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(evt.Source, "mcp", StringComparison.OrdinalIgnoreCase))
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
            var watcher = new FileSystemWatcher(fullWs)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size,
                InternalBufferSize = 32768
            };
            watcher.Created += OnFileChanged;
            watcher.Changed += OnFileChanged;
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

        _watchedDirectory = null;
        _signalFilePath = null;
        _draftFilePath = null;
        _lastDraftHash = null;
        _lastSeenBuildKey = null;
        _pendingSignalCheck = false;
        _pendingDraftCheck = false;
        _seenSignalIds.Clear();
        _seenSignalOrder.Clear();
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

            bool matched = false;
            if (_signalFilePath is not null && string.Equals(normalized, _signalFilePath, PathComparison))
            {
                _pendingSignalCheck = true;
                matched = true;
            }
            else if (_draftFilePath is not null && string.Equals(normalized, _draftFilePath, PathComparison))
            {
                _pendingDraftCheck = true;
                matched = true;
            }

            if (matched)
            {
                try
                {
                    _debounceTimer?.Change(_debounceMs, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private void FlushPendingChanges()
    {
        string? watchedDir;
        string? signalPath;
        string? draftPath;
        bool checkSignal;
        bool checkDraft;

        lock (_gate)
        {
            if (_disposed || _watchedDirectory is null)
                return;

            watchedDir = _watchedDirectory;
            signalPath = _signalFilePath;
            draftPath = _draftFilePath;
            checkSignal = _pendingSignalCheck;
            checkDraft = _pendingDraftCheck;
            _pendingSignalCheck = false;
            _pendingDraftCheck = false;
        }

        if (!checkSignal && !checkDraft)
            return;

        DraftUpdatedEvent? draftToPublish = null;
        WebAppBuiltEvent? webAppToPublish = null;
        bool draftHandledBySignal = false;

        if ((checkSignal || checkDraft) && signalPath is not null && File.Exists(signalPath))
        {
            var raw = TryReadTextWithRetry(signalPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var fields = ParseKeyValueLines(raw);
                fields.TryGetValue("id", out var signalId);
                fields.TryGetValue("event", out var eventType);
                fields.TryGetValue("source", out var source);

                bool isNewSignal;
                lock (_gate)
                {
                    if (_disposed || !string.Equals(_watchedDirectory, watchedDir, PathComparison))
                        return;

                    isNewSignal = string.IsNullOrWhiteSpace(signalId) || RememberSignalIdLocked(signalId);
                }

                if (isNewSignal)
                {
                    var currentDraftHash = draftPath is not null ? TryComputeFileHash(draftPath) : null;

                    if (string.Equals(source, "gui", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(source, "mcp", StringComparison.OrdinalIgnoreCase))
                    {
                        // Suppress self-originated GUI/MCP signals, sync draft hash, and record any embedded build key
                        // so subsequent external signals do not re-emit the same build.
                        var suppressedBuildKey = TryExtractBuildKey(
                            fields,
                            string.Equals(eventType, "webapp_built", StringComparison.OrdinalIgnoreCase));
                        lock (_gate)
                        {
                            if (currentDraftHash is not null)
                                _lastDraftHash = currentDraftHash;
                            if (!string.IsNullOrWhiteSpace(suppressedBuildKey))
                                _lastSeenBuildKey = suppressedBuildKey;
                        }
                        draftHandledBySignal = true;
                    }
                    else if (string.Equals(eventType, "draft_updated", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_gate)
                        {
                            if (currentDraftHash is not null)
                                _lastDraftHash = currentDraftHash;
                        }
                        draftHandledBySignal = true;

                        fields.TryGetValue("workspace_path", out var wsPath);
                        fields.TryGetValue("op", out var op);
                        fields.TryGetValue("summary", out var summary);
                        fields.TryGetValue("target_component_id", out var compId);
                        fields.TryGetValue("target_spec_id", out var specId);

                        draftToPublish = new DraftUpdatedEvent(
                            WorkspacePath: string.IsNullOrWhiteSpace(wsPath) ? watchedDir : wsPath,
                            Op: string.IsNullOrWhiteSpace(op) ? "external" : op,
                            Summary: string.IsNullOrWhiteSpace(summary) ? "Workspace draft updated externally." : summary,
                            TargetComponentId: string.IsNullOrWhiteSpace(compId) ? null : compId,
                            TargetSpecId: string.IsNullOrWhiteSpace(specId) ? null : specId,
                            Source: string.IsNullOrWhiteSpace(source) ? "external" : source,
                            SignalPath: signalPath);

                        if (fields.TryGetValue("latest_build_path", out var latestBuildPath) &&
                            !string.IsNullOrWhiteSpace(latestBuildPath))
                        {
                            var buildKey = TryExtractBuildKey(fields, isWebAppBuiltEvent: false);
                            bool shouldPublishBuild = false;
                            if (!string.IsNullOrWhiteSpace(buildKey))
                            {
                                lock (_gate)
                                {
                                    if (!string.Equals(_lastSeenBuildKey, buildKey, StringComparison.Ordinal))
                                    {
                                        _lastSeenBuildKey = buildKey;
                                        shouldPublishBuild = true;
                                    }
                                }
                            }

                            if (shouldPublishBuild)
                            {
                                fields.TryGetValue("latest_build_workspace_id", out var latestWsId);
                                fields.TryGetValue("latest_build_title", out var latestTitle);
                                webAppToPublish = new WebAppBuiltEvent(
                                    WorkspaceId: latestWsId ?? string.Empty,
                                    StorageDirectory: watchedDir,
                                    WebOutputDirectory: latestBuildPath,
                                    Title: string.IsNullOrWhiteSpace(latestTitle) ? (latestWsId ?? "WebApp") : latestTitle,
                                    SignalPath: signalPath,
                                    Source: string.IsNullOrWhiteSpace(source) ? "external" : source);
                            }
                        }
                    }
                    else if (string.Equals(eventType, "webapp_built", StringComparison.OrdinalIgnoreCase))
                    {
                        var buildKey = TryExtractBuildKey(fields, isWebAppBuiltEvent: true);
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
                            fields.TryGetValue("workspace_id", out var wsId);
                            fields.TryGetValue("path", out var webPath);
                            fields.TryGetValue("title", out var title);

                            webAppToPublish = new WebAppBuiltEvent(
                                WorkspaceId: wsId ?? string.Empty,
                                StorageDirectory: watchedDir,
                                WebOutputDirectory: webPath ?? string.Empty,
                                Title: string.IsNullOrWhiteSpace(title) ? (wsId ?? "WebApp") : title,
                                SignalPath: signalPath,
                                Source: string.IsNullOrWhiteSpace(source) ? "external" : source);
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
                    draftToPublish = new DraftUpdatedEvent(
                        WorkspacePath: watchedDir,
                        Op: "external-file",
                        Summary: "Detected external update to .meloberry/draft.json.",
                        Source: "external-file",
                        SignalPath: draftPath);
                }
            }
        }

        if (draftToPublish is not null)
            _eventBus.PublishDraftUpdated(draftToPublish);

        if (webAppToPublish is not null)
            _eventBus.PublishWebAppBuilt(webAppToPublish);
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

    private static string? TryExtractBuildKey(IReadOnlyDictionary<string, string> fields, bool isWebAppBuiltEvent)
    {
        if (isWebAppBuiltEvent)
        {
            if (fields.TryGetValue("id", out var id) && !string.IsNullOrWhiteSpace(id))
                return id;
            if (fields.TryGetValue("timestamp", out var ts) && !string.IsNullOrWhiteSpace(ts))
                return ts;
            return null;
        }

        if (fields.TryGetValue("latest_build_id", out var buildId) && !string.IsNullOrWhiteSpace(buildId))
            return buildId;
        if (fields.TryGetValue("latest_build_timestamp", out var buildTs) && !string.IsNullOrWhiteSpace(buildTs))
            return buildTs;
        return null;
    }

    private static Dictionary<string, string> ParseKeyValueLines(string raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(raw);
        while (reader.ReadLine() is { } line)
        {
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(key))
                map[key] = value;
        }
        return map;
    }

    private static string? TryReadTextWithRetry(string path)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd();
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
