using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;

namespace Meloberry.Infrastructure.LiveSync;

internal sealed record EventLogReadSnapshot(long StartOffset, string? ExpectedFingerprint);

internal sealed record EventLogReadBatch(List<string> Lines, long NextOffset, string? NextFingerprint);

internal sealed record EventLogFlushOutcome(
    List<DraftUpdatedEvent> DraftEvents,
    List<WebAppBuiltEvent> WebAppEvents,
    List<WorkspaceAssetsUpdatedEvent> AssetEvents,
    List<string> SignaledAssets,
    bool SawDraftSignal);

/// <summary>
/// Tails append-only <c>.meloberry/events.jsonl</c> from EOF, detects trim rewrites
/// via a 256-byte prefix fingerprint, deduplicates signal IDs, and suppresses GUI echoes.
/// </summary>
internal sealed class WorkspaceEventLogTailer
{
    private const int MaxSeenSignalIds = 512;

    private readonly HashSet<string> _seenSignalIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _seenSignalOrder = new();
    private long _lastOffset;
    private string? _lastFingerprint;
    private string? _lastSeenBuildKey;

    public void Reset()
    {
        _lastOffset = 0;
        _lastFingerprint = null;
        _lastSeenBuildKey = null;
        _seenSignalIds.Clear();
        _seenSignalOrder.Clear();
    }

    public void SeedFromExistingFile(string eventsPath)
    {
        Reset();
        if (!File.Exists(eventsPath))
            return;

        try
        {
            using var fs = new FileStream(eventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _lastFingerprint = ReadPrefixFingerprint(fs);
            fs.Seek(0, SeekOrigin.Begin);
            _lastOffset = fs.Length;
            using var reader = new StreamReader(fs, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var entry = JsonSerializer.Deserialize<FileBuildSignalWriter.WorkspaceEventLogEntry>(line, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
                    if (entry is null) continue;
                    if (!string.IsNullOrWhiteSpace(entry.Id))
                        RememberSignalId(entry.Id);
                    if (string.Equals(entry.Event, "webapp_built", StringComparison.OrdinalIgnoreCase))
                    {
                        var key = !string.IsNullOrWhiteSpace(entry.Id) ? entry.Id : entry.Timestamp;
                        if (!string.IsNullOrWhiteSpace(key))
                            _lastSeenBuildKey = key;
                    }
                }
                catch
                {
                    // Ignore malformed historical lines while seeding EOF.
                }
            }
        }
        catch
        {
            _lastOffset = 0;
        }
    }

    public EventLogReadSnapshot CaptureSnapshot() => new(_lastOffset, _lastFingerprint);

    public void CommitReadCursor(long nextOffset, string? nextFingerprint)
    {
        _lastOffset = nextOffset;
        _lastFingerprint = nextFingerprint;
    }

    public static EventLogReadBatch ReadAppendedLinesWithRetry(
        string eventsPath,
        EventLogReadSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
                return new([], snapshot.StartOffset, snapshot.ExpectedFingerprint);

            try
            {
                using var fs = new FileStream(eventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var currentFingerprint = ReadPrefixFingerprint(fs);
                bool rewritten = snapshot.StartOffset > fs.Length ||
                                 (snapshot.StartOffset > 0 && snapshot.ExpectedFingerprint is not null &&
                                  !string.Equals(currentFingerprint, snapshot.ExpectedFingerprint, StringComparison.Ordinal));
                long effectiveStart = rewritten ? 0 : snapshot.StartOffset;
                long toRead = fs.Length - effectiveStart;
                if (toRead <= 0)
                    return new([], effectiveStart, currentFingerprint);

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
                    return new([], effectiveStart, currentFingerprint);

                var text = Encoding.UTF8.GetString(buf, 0, lastNewline + 1);
                var lines = new List<string>();
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.TrimEnd('\r');
                    if (!string.IsNullOrWhiteSpace(line))
                        lines.Add(line);
                }

                return new(lines, effectiveStart + lastNewline + 1, currentFingerprint);
            }
            catch (IOException) when (attempt < 5)
            {
                if (WaitForRetry(cancellationToken))
                    return new([], snapshot.StartOffset, snapshot.ExpectedFingerprint);
            }
            catch
            {
                return new([], snapshot.StartOffset, snapshot.ExpectedFingerprint);
            }
        }

        return new([], snapshot.StartOffset, snapshot.ExpectedFingerprint);
    }

    public EventLogFlushOutcome ProcessLines(
        IReadOnlyList<string> newLines,
        string watchedDir,
        string eventsPath)
    {
        var draftEvents = new List<DraftUpdatedEvent>();
        var webAppEvents = new List<WebAppBuiltEvent>();
        var assetEvents = new List<WorkspaceAssetsUpdatedEvent>();
        var signaledAssets = new List<string>();
        bool sawDraftSignal = false;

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

            if (!string.IsNullOrWhiteSpace(entry.Id) && !RememberSignalId(entry.Id))
                continue;

            if (string.Equals(entry.Source, "gui", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(entry.Event, "draft_updated", StringComparison.OrdinalIgnoreCase))
                    sawDraftSignal = true;
                else if (string.Equals(entry.Event, "webapp_built", StringComparison.OrdinalIgnoreCase))
                {
                    var suppressedKey = !string.IsNullOrWhiteSpace(entry.Id) ? entry.Id : entry.Timestamp;
                    if (!string.IsNullOrWhiteSpace(suppressedKey))
                        _lastSeenBuildKey = suppressedKey;
                }
                else if (string.Equals(entry.Event, "assets_updated", StringComparison.OrdinalIgnoreCase) && entry.ChangedAssets is { Count: > 0 })
                    signaledAssets.AddRange(entry.ChangedAssets);

                continue;
            }

            if (string.Equals(entry.Event, "draft_updated", StringComparison.OrdinalIgnoreCase))
            {
                sawDraftSignal = true;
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
                if (!string.IsNullOrWhiteSpace(buildKey))
                {
                    if (string.Equals(_lastSeenBuildKey, buildKey, StringComparison.Ordinal))
                        continue;
                    _lastSeenBuildKey = buildKey;
                }

                webAppEvents.Add(new WebAppBuiltEvent(
                    WorkspaceId: entry.WorkspaceId ?? string.Empty,
                    StorageDirectory: watchedDir,
                    WebOutputDirectory: entry.WebOutputPath ?? string.Empty,
                    Title: string.IsNullOrWhiteSpace(entry.Title) ? (entry.WorkspaceId ?? "WebApp") : entry.Title,
                    SignalPath: eventsPath,
                    Source: string.IsNullOrWhiteSpace(entry.Source) ? "external" : entry.Source));
            }
            else if (string.Equals(entry.Event, "assets_updated", StringComparison.OrdinalIgnoreCase))
            {
                var changed = entry.ChangedAssets ?? [];
                if (changed.Count > 0)
                {
                    signaledAssets.AddRange(changed);
                    assetEvents.Add(new WorkspaceAssetsUpdatedEvent(
                        WorkspacePath: string.IsNullOrWhiteSpace(entry.WorkspacePath) ? watchedDir : entry.WorkspacePath,
                        ChangedRelativePaths: changed,
                        Source: string.IsNullOrWhiteSpace(entry.Source) ? "external" : entry.Source));
                }
            }
        }

        return new(draftEvents, webAppEvents, assetEvents, signaledAssets, sawDraftSignal);
    }

    private bool RememberSignalId(string signalId)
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

    internal static bool WaitForRetry(CancellationToken cancellationToken)
    {
        try
        {
            return cancellationToken.WaitHandle.WaitOne(25);
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }
}
