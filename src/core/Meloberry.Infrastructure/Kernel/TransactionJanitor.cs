using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Deterministically sweeps orphaned <c>mby_tx_*</c> transaction backup directories left behind
/// by prior crashes or power loss, using each directory's exclusive <c>.tx.lock</c> file so active
/// transactions in other threads or processes are never touched.
/// </summary>
internal static class TransactionJanitor
{
    private static readonly TimeSpan LocklessOrphanGracePeriod = TimeSpan.FromSeconds(5);

    public static int SweepOrphanedTransactions(
        IKernelDiagnostics? diagnostics = null,
        string? rootDirectory = null)
    {
        var targetRoot = string.IsNullOrWhiteSpace(rootDirectory) ? Path.GetTempPath() : rootDirectory;
        if (!Directory.Exists(targetRoot))
            return 0;

        int swept = 0;
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateDirectories(targetRoot, "mby_tx_*");
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(TransactionJanitor),
                $"Failed to enumerate transaction temp directories in '{targetRoot}'.",
                ex);
            return 0;
        }

        foreach (var dir in candidates)
        {
            if (!TryClaimOrphanDirectory(dir))
                continue;

            if (FileIoRetry.TryDeleteDirectoryWithRetry(dir, diagnostics, nameof(TransactionJanitor)))
            {
                swept++;
                diagnostics?.Record(
                    KernelDiagnosticSeverity.Info,
                    nameof(TransactionJanitor),
                    $"Swept orphaned transaction directory '{dir}'.");
            }
        }

        return swept;
    }

    private static bool TryClaimOrphanDirectory(string txDir)
    {
        var lockPath = Path.Combine(txDir, ActiveChainTransaction.LockFileName);
        if (File.Exists(lockPath))
        {
            try
            {
                using var probe = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                // Held by an active transaction in this or another process.
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        // Legacy or interrupted directory without a .tx.lock file: wait past creation grace period.
        try
        {
            var createdUtc = Directory.GetCreationTimeUtc(txDir);
            return DateTime.UtcNow - createdUtc >= LocklessOrphanGracePeriod;
        }
        catch
        {
            return false;
        }
    }
}
