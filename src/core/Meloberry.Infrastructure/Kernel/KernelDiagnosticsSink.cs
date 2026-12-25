using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Thread-safe in-memory ring buffer (default 256 events) + best-effort size-rotating JSONL sink
/// at <c>{AppDataDirectory}/logs/kernel.jsonl</c> (rotates to <c>kernel.jsonl.1</c> at 1 MB).
/// Directories and log files are created lazily on first recorded event.
/// </summary>
public sealed class KernelDiagnosticsSink : IKernelDiagnostics
{
    public const int DefaultRingBufferCapacity = 256;
    public const long DefaultMaxLogFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    private readonly MeloberryStorageOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly int _maxRingEntries;
    private readonly long _maxLogFileBytes;
    private readonly Lock _gate = new();
    private readonly Queue<KernelDiagnosticEvent> _ring = new();

    public KernelDiagnosticsSink(
        MeloberryStorageOptions options,
        TimeProvider? timeProvider = null)
        : this(options, timeProvider, DefaultRingBufferCapacity, DefaultMaxLogFileBytes)
    {
    }

    internal KernelDiagnosticsSink(
        MeloberryStorageOptions options,
        TimeProvider? timeProvider,
        int maxRingBufferEntries,
        long maxLogFileBytes)
    {
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxRingEntries = Math.Max(1, maxRingBufferEntries);
        _maxLogFileBytes = Math.Max(256, maxLogFileBytes);
    }

    public string LogFilePath => Path.Combine(_options.LogsDirectory, "kernel.jsonl");
    public string BackupLogFilePath => Path.Combine(_options.LogsDirectory, "kernel.jsonl.1");

    public void Record(
        KernelDiagnosticSeverity severity,
        string source,
        string message,
        Exception? exception = null)
    {
        var evt = new KernelDiagnosticEvent(
            TimestampUtc: _timeProvider.GetUtcNow(),
            Severity: severity,
            Source: string.IsNullOrWhiteSpace(source) ? "Kernel" : source,
            Message: message ?? string.Empty,
            ExceptionType: exception?.GetType().Name,
            ExceptionMessage: exception?.Message);

        lock (_gate)
        {
            _ring.Enqueue(evt);
            while (_ring.Count > _maxRingEntries)
                _ring.Dequeue();

            TryAppendToLogFile(evt);
        }
    }

    public IReadOnlyList<KernelDiagnosticEvent> GetRecentEvents()
    {
        lock (_gate)
        {
            return [.. _ring];
        }
    }

    private void TryAppendToLogFile(KernelDiagnosticEvent evt)
    {
        try
        {
            var logsDir = _options.LogsDirectory;
            if (string.IsNullOrWhiteSpace(logsDir))
                return;

            Directory.CreateDirectory(logsDir);
            var logPath = LogFilePath;
            var line = JsonSerializer.Serialize(evt, JsonOptions) + "\n";
            var lineByteCount = Encoding.UTF8.GetByteCount(line);

            if (File.Exists(logPath))
            {
                var info = new FileInfo(logPath);
                if (info.Length > 0 && info.Length + lineByteCount > _maxLogFileBytes)
                {
                    File.Move(logPath, BackupLogFilePath, overwrite: true);
                }
            }

            File.AppendAllText(logPath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // Diagnostics persistence is strictly best-effort and must never crash callers.
        }
    }
}
