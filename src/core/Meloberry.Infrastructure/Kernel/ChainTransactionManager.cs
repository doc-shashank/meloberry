using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

public sealed class ChainTransactionManager : IChainTransactionManager
{
    private readonly MeloberryStorageOptions _options;
    private readonly IKernelDiagnostics? _diagnostics;
    private readonly string _txTempRoot;
    private readonly AsyncLocal<ActiveChainTransaction?> _current = new();
    private int _janitorSwept;

    public ChainTransactionManager(
        MeloberryStorageOptions options,
        IKernelDiagnostics? diagnostics = null)
        : this(options, diagnostics, transactionTempRoot: null)
    {
    }

    internal ChainTransactionManager(
        MeloberryStorageOptions options,
        IKernelDiagnostics? diagnostics,
        string? transactionTempRoot)
    {
        _options = options;
        _diagnostics = diagnostics;
        _txTempRoot = string.IsNullOrWhiteSpace(transactionTempRoot) ? Path.GetTempPath() : transactionTempRoot;
    }

    public IChainTransactionScope Begin()
    {
        if (Interlocked.Exchange(ref _janitorSwept, 1) == 0)
            TransactionJanitor.SweepOrphanedTransactions(_diagnostics, _txTempRoot);

        Directory.CreateDirectory(_txTempRoot);
        var txRoot = Path.Combine(_txTempRoot, $"mby_tx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(txRoot);

        var lockPath = Path.Combine(txRoot, ActiveChainTransaction.LockFileName);
        var lockStream = new FileStream(lockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        try
        {
            bool appSettingsExisted = File.Exists(_options.AppSettingsDbPath);
            string? appSettingsBackup = null;
            if (appSettingsExisted)
            {
                SqlitePoolCleaner.CheckpointWalIfPresent(_options.AppSettingsDbPath, _diagnostics);
                SqlitePoolCleaner.ClearPoolForDatabase(_options.AppSettingsDbPath);
                appSettingsBackup = Path.Combine(txRoot, "app_settings.db.bak");
                FileIoRetry.CopyFileWithRetry(_options.AppSettingsDbPath, appSettingsBackup, overwrite: true);
            }

            var active = new ActiveChainTransaction(txRoot, lockStream, appSettingsExisted, appSettingsBackup, _diagnostics);
            var previous = _current.Value;
            _current.Value = active;
            return new ScopeHandle(this, active, previous);
        }
        catch
        {
            lockStream.Dispose();
            FileIoRetry.TryDeleteDirectoryWithRetry(txRoot, _diagnostics, nameof(ChainTransactionManager));
            throw;
        }
    }

    public void NotifyWorkspaceMutating(string storageDirectory)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory))
            return;

        _current.Value?.TrackWorkspaceMutation(storageDirectory);
    }

    public void NotifyDirectoryMutating(string directory) =>
        NotifyOutputDirectoryMutating(directory);

    public void BackupFileForRollback(string filePath) =>
        NotifyOutputFileMutating(filePath);

    internal void NotifyWorkspaceDeleting(string storageDirectory)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory))
            return;

        _current.Value?.TrackWorkspaceDeletion(storageDirectory);
    }

    internal void NotifyOutputDirectoryMutating(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return;

        _current.Value?.TrackDirectory(outputDirectory);
    }

    internal void NotifyOutputFileMutating(string outputFilePath)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
            return;

        _current.Value?.TrackFile(outputFilePath);
    }

    private void Commit(ActiveChainTransaction active, ActiveChainTransaction? previous)
    {
        if (active.Committed || active.RolledBack)
            return;

        active.Committed = true;
        _current.Value = previous;

        try
        {
            if (previous is not null && !previous.Committed && !previous.RolledBack)
                active.MergeIntoParent(previous);
        }
        finally
        {
            active.ReleaseLock();
            FileIoRetry.TryDeleteDirectoryWithRetry(active.TxRoot, _diagnostics, nameof(ChainTransactionManager));
        }
    }

    private void Rollback(ActiveChainTransaction active, ActiveChainTransaction? previous)
    {
        if (active.Committed || active.RolledBack)
            return;

        active.RolledBack = true;
        _current.Value = previous;

        try
        {
            active.RestoreAll(_options.AppSettingsDbPath);
        }
        finally
        {
            active.ReleaseLock();
            FileIoRetry.TryDeleteDirectoryWithRetry(active.TxRoot, _diagnostics, nameof(ChainTransactionManager));
        }
    }

    private sealed class ScopeHandle(
        ChainTransactionManager owner,
        ActiveChainTransaction active,
        ActiveChainTransaction? previous) : IChainTransactionScope
    {
        private bool _disposed;

        public void Commit() => owner.Commit(active, previous);

        public void Rollback() => owner.Rollback(active, previous);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (!active.Committed && !active.RolledBack)
                owner.Rollback(active, previous);
            else if (ReferenceEquals(owner._current.Value, active))
                owner._current.Value = previous;
        }
    }
}
