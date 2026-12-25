using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

public sealed class MonotonicTimestampIdGenerator(
    MeloberryStorageOptions? options = null,
    TimeProvider? timeProvider = null,
    IKernelDiagnostics? diagnostics = null) : IIdGenerator
{
    private const int LeaseWindowMs = 64;
    private static readonly TimeSpan MutexAcquireTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private long _lastEpochMs;
    private long _leasedUntilMs;

    public string NewSessionId() => $"Session_{NextTimestampStamp()}";
    public string NewComponentId() => $"Component_{NextTimestampStamp()}";
    public string NewArticleBlockId() => $"ArtComp_{NextTimestampStamp()}";
    public string NewQuestionId() => $"Q_{NextTimestampStamp()}";
    public string NewDocumentId() => $"Doc_{NextTimestampStamp()}";
    public string NewFigureId() => $"Fig_{NextTimestampStamp()}";

    private string NextTimestampStamp()
    {
        long nextMs;
        lock (_gate)
        {
            long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            string? appDataDir = options?.AppDataDirectory;
            if (string.IsNullOrWhiteSpace(appDataDir))
            {
                nextMs = nowMs <= _lastEpochMs ? _lastEpochMs + 1 : nowMs;
            }
            else if (nowMs <= _leasedUntilMs && _lastEpochMs < _leasedUntilMs)
            {
                nextMs = Math.Max(nowMs, _lastEpochMs + 1);
            }
            else
            {
                (nextMs, _leasedUntilMs) = ReserveCrossProcessLease(appDataDir, nowMs, _lastEpochMs);
            }
            _lastEpochMs = nextMs;
        }
        return DateTimeOffset.FromUnixTimeMilliseconds(nextMs).ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
    }

    private (long NextMs, long LeasedUntilMs) ReserveCrossProcessLease(string appDataDir, long nowMs, long inProcessLast)
    {
        try
        {
            Directory.CreateDirectory(appDataDir);
            string clockPath = Path.Combine(appDataDir, ".mby_id_clock");
            string mutexName = BuildMutexName(appDataDir);

            using var mutex = new Mutex(initiallyOwned: false, mutexName);
            bool acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(MutexAcquireTimeout);
                }
                catch (AbandonedMutexException ex)
                {
                    acquired = true;
                    diagnostics?.Record(
                        KernelDiagnosticSeverity.Warning,
                        nameof(MonotonicTimestampIdGenerator),
                        $"Acquired abandoned ID clock mutex '{mutexName}' after a prior process exited unexpectedly.",
                        ex);
                }

                if (!acquired)
                {
                    diagnostics?.Record(
                        KernelDiagnosticSeverity.Warning,
                        nameof(MonotonicTimestampIdGenerator),
                        $"Timed out waiting for ID clock mutex '{mutexName}'; falling back to in-process monotonic clock.");
                    long fallback = nowMs <= inProcessLast ? inProcessLast + 1 : nowMs;
                    return (fallback, 0);
                }

                long persisted = 0;
                if (File.Exists(clockPath))
                {
                    var raw = FileIoRetry.ExecuteWithRetry(() => File.ReadAllText(clockPath));
                    long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out persisted);
                }

                long baseline = Math.Max(inProcessLast, persisted);
                long startMs = nowMs <= baseline ? baseline + 1 : nowMs;
                long leasedUntil = startMs + LeaseWindowMs - 1;
                FileIoRetry.WriteAllTextWithRetry(clockPath, leasedUntil.ToString(CultureInfo.InvariantCulture));
                return (startMs, leasedUntil);
            }
            finally
            {
                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                }
            }
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(MonotonicTimestampIdGenerator),
                $"Cross-process ID lease reservation failed in '{appDataDir}'; falling back to in-process monotonic clock.",
                ex);
            long fallback = nowMs <= inProcessLast ? inProcessLast + 1 : nowMs;
            return (fallback, 0);
        }
    }

    internal static string BuildMutexName(string appDataDir)
    {
        var normalized = Path.GetFullPath(appDataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
            normalized = normalized.ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var suffix = Convert.ToHexStringLower(hash.AsSpan(0, 8));
        return $@"Local\Meloberry_IdClock_{suffix}";
    }
}
