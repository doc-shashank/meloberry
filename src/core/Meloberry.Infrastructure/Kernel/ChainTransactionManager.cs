using Meloberry.Application.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Kernel;

public sealed class ChainTransactionManager(MeloberryStorageOptions options) : IChainTransactionManager
{
    private readonly AsyncLocal<ActiveChainTransaction?> _current = new();

    public IChainTransactionScope Begin()
    {
        var txRoot = Path.Combine(Path.GetTempPath(), $"mby_tx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(txRoot);

        bool appSettingsExisted = File.Exists(options.AppSettingsDbPath);
        string? appSettingsBackup = null;
        if (appSettingsExisted)
        {
            CheckpointWalIfPresent(options.AppSettingsDbPath);
            ClearPoolForDatabase(options.AppSettingsDbPath);
            appSettingsBackup = Path.Combine(txRoot, "app_settings.db.bak");
            File.Copy(options.AppSettingsDbPath, appSettingsBackup, overwrite: true);
        }

        var active = new ActiveChainTransaction(txRoot, appSettingsExisted, appSettingsBackup);
        var previous = _current.Value;
        _current.Value = active;
        return new ScopeHandle(this, active, previous);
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
        TryDeleteDirectory(active.TxRoot);
    }

    private void Rollback(ActiveChainTransaction active, ActiveChainTransaction? previous)
    {
        if (active.Committed || active.RolledBack)
            return;

        active.RolledBack = true;
        _current.Value = previous;

        var trackedFiles = active.GetTrackedFilesSnapshot();
        var trackedDirs = active.GetTrackedDirectoriesSnapshot();
        var deletedWorkspaces = active.GetDeletedWorkspacesSnapshot();
        var mutatedWorkspaces = active.GetMutatedWorkspacesSnapshot();

        ClearPoolForDatabase(options.AppSettingsDbPath);
        foreach (var file in trackedFiles)
        {
            if (file.FullPath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                ClearPoolForDatabase(file.FullPath);
        }
        foreach (var dir in trackedDirs)
            ClearPoolsInDirectory(dir.FullDirectory);
        foreach (var delWs in deletedWorkspaces)
            ClearPoolsInDirectory(delWs.FullDirectory);
        foreach (var ws in mutatedWorkspaces)
        {
            if (!string.IsNullOrWhiteSpace(ws.DbPath))
                ClearPoolForDatabase(ws.DbPath);
            ClearPoolsInDirectory(ws.FullDirectory);
        }

        foreach (var file in trackedFiles)
        {
            if (!file.Existed)
            {
                TryDeleteFile(file.FullPath);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(file.BackupPath) && File.Exists(file.BackupPath))
            {
                var parentDir = Path.GetDirectoryName(file.FullPath);
                if (!string.IsNullOrWhiteSpace(parentDir))
                    Directory.CreateDirectory(parentDir);
                File.Copy(file.BackupPath, file.FullPath, overwrite: true);
            }
        }

        foreach (var dir in trackedDirs)
        {
            if (!dir.Existed)
            {
                TryDeleteDirectory(dir.FullDirectory);
                continue;
            }

            Directory.CreateDirectory(dir.FullDirectory);
            ClearDirectoryContents(dir.FullDirectory);
            if (!string.IsNullOrWhiteSpace(dir.BackupDirectory) && Directory.Exists(dir.BackupDirectory))
                CopyDirectoryContents(dir.BackupDirectory, dir.FullDirectory);
        }

        foreach (var delWs in deletedWorkspaces)
        {
            if (!string.IsNullOrWhiteSpace(delWs.MovedBackupDirectory) && Directory.Exists(delWs.MovedBackupDirectory))
            {
                if (Directory.Exists(delWs.FullDirectory))
                    TryDeleteDirectory(delWs.FullDirectory);
                var parentDir = Path.GetDirectoryName(delWs.FullDirectory);
                if (!string.IsNullOrWhiteSpace(parentDir))
                    Directory.CreateDirectory(parentDir);
                MoveDirectoryAcrossVolumesSafe(delWs.MovedBackupDirectory, delWs.FullDirectory);
            }
        }

        var deletedWorkspacePaths = new HashSet<string>(
            deletedWorkspaces.Select(d => d.FullDirectory),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var ws in mutatedWorkspaces)
        {
            if (!ws.Existed)
            {
                if (!deletedWorkspacePaths.Contains(ws.FullDirectory))
                    TryDeleteDirectory(ws.FullDirectory);
                continue;
            }

            Directory.CreateDirectory(ws.FullDirectory);
            if (!string.IsNullOrWhiteSpace(ws.DbPath))
            {
                DeleteSqliteSidecars(ws.DbPath);
                if (ws.DbExisted && !string.IsNullOrWhiteSpace(ws.DbBackupPath) && File.Exists(ws.DbBackupPath))
                    File.Copy(ws.DbBackupPath, ws.DbPath, overwrite: true);
                else if (!ws.DbExisted)
                    TryDeleteFile(ws.DbPath);
            }

            var assetsDir = Path.Combine(ws.FullDirectory, "assets");
            if (ws.AssetsDirExisted)
            {
                if (Directory.Exists(assetsDir))
                {
                    foreach (var file in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories))
                    {
                        var fullFile = Path.GetFullPath(file);
                        if (ws.InitialAssetFiles is null || !ws.InitialAssetFiles.Contains(fullFile))
                            TryDeleteFile(fullFile);
                    }

                    foreach (var subDir in Directory.EnumerateDirectories(assetsDir, "*", SearchOption.AllDirectories)
                                 .OrderByDescending(d => d.Length))
                    {
                        var fullSubDir = Path.GetFullPath(subDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if ((ws.InitialAssetDirectories is null || !ws.InitialAssetDirectories.Contains(fullSubDir)) &&
                            Directory.Exists(fullSubDir) &&
                            !Directory.EnumerateFileSystemEntries(fullSubDir).Any())
                        {
                            TryDeleteDirectory(fullSubDir);
                        }
                    }
                }
            }
            else if (Directory.Exists(assetsDir))
            {
                TryDeleteDirectory(assetsDir);
            }
        }

        DeleteSqliteSidecars(options.AppSettingsDbPath);
        if (active.AppSettingsExisted && !string.IsNullOrWhiteSpace(active.AppSettingsBackupPath) && File.Exists(active.AppSettingsBackupPath))
        {
            var appDir = Path.GetDirectoryName(options.AppSettingsDbPath);
            if (!string.IsNullOrWhiteSpace(appDir))
                Directory.CreateDirectory(appDir);
            File.Copy(active.AppSettingsBackupPath, options.AppSettingsDbPath, overwrite: true);
        }
        else if (!active.AppSettingsExisted && File.Exists(options.AppSettingsDbPath))
        {
            File.Delete(options.AppSettingsDbPath);
        }

        TryDeleteDirectory(active.TxRoot);
    }

    private static void MoveDirectoryAcrossVolumesSafe(string sourceDir, string destinationDir)
    {
        try
        {
            Directory.Move(sourceDir, destinationDir);
        }
        catch (IOException)
        {
            CopyDirectoryContents(sourceDir, destinationDir);
            TryDeleteDirectory(sourceDir);
        }
    }

    internal static void ClearPoolForDatabase(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
            return;

        var fullPath = Path.GetFullPath(dbPath);
        using (var nonPooled = new SqliteConnection($"Data Source={fullPath};Pooling=False"))
            SqliteConnection.ClearPool(nonPooled);
        using (var pooled = new SqliteConnection($"Data Source={fullPath}"))
            SqliteConnection.ClearPool(pooled);
    }

    internal static void ClearPoolsInDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        try
        {
            foreach (var dbFile in Directory.EnumerateFiles(directory, "*.db", SearchOption.AllDirectories))
                ClearPoolForDatabase(dbFile);
        }
        catch (IOException)
        {
            // Ignore transient filesystem errors during pool cleanup.
        }
    }

    private static void CheckpointWalIfPresent(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath) || !File.Exists(dbPath + "-wal"))
            return;

        try
        {
            using var conn = new SqliteConnection($"Data Source={Path.GetFullPath(dbPath)};Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Ignore transient checkpoint failures; ClearPool + sidecar cleanup handles fallback.
        }
    }

    private static void DeleteSqliteSidecars(string dbPath)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecar = dbPath + suffix;
            if (File.Exists(sidecar))
                try { File.Delete(sidecar); } catch { }
        }
    }

    private static void ClearDirectoryContents(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            File.Delete(file);
        foreach (var subDir in Directory.EnumerateDirectories(directory))
            Directory.Delete(subDir, recursive: true);
    }

    private static void CopyDirectoryContents(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryContents(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private sealed record TrackedDirectory(string FullDirectory, bool Existed, string? BackupDirectory);
    private sealed record TrackedFile(string FullPath, bool Existed, string? BackupPath);
    private sealed record TrackedWorkspaceMutation(
        string FullDirectory,
        bool Existed,
        string? DbPath,
        bool DbExisted,
        string? DbBackupPath,
        bool AssetsDirExisted,
        HashSet<string>? InitialAssetFiles,
        HashSet<string>? InitialAssetDirectories);
    private sealed record TrackedWorkspaceDeletion(string FullDirectory, string? MovedBackupDirectory);

    private sealed class ActiveChainTransaction(string txRoot, bool appSettingsExisted, string? appSettingsBackupPath)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, TrackedDirectory> _trackedDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TrackedFile> _trackedFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TrackedWorkspaceMutation> _mutatedWorkspaces = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TrackedWorkspaceDeletion> _deletedWorkspaces = new(StringComparer.OrdinalIgnoreCase);

        public string TxRoot { get; } = txRoot;
        public bool AppSettingsExisted { get; } = appSettingsExisted;
        public string? AppSettingsBackupPath { get; } = appSettingsBackupPath;
        public bool Committed { get; set; }
        public bool RolledBack { get; set; }

        public void TrackWorkspaceMutation(string directory)
        {
            var fullDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            lock (_gate)
            {
                if (_mutatedWorkspaces.ContainsKey(fullDir))
                    return;

                if (!Directory.Exists(fullDir))
                {
                    _mutatedWorkspaces[fullDir] = new TrackedWorkspaceMutation(
                        fullDir, Existed: false, DbPath: null, DbExisted: false, DbBackupPath: null,
                        AssetsDirExisted: false, InitialAssetFiles: null, InitialAssetDirectories: null);
                    return;
                }

                var wsId = Path.GetFileName(fullDir);
                var dbPath = Path.Combine(fullDir, $"{wsId}.db");
                CheckpointWalIfPresent(dbPath);
                ClearPoolForDatabase(dbPath);
                ClearPoolsInDirectory(fullDir);
                bool dbExisted = File.Exists(dbPath);
                string? dbBackupPath = null;
                if (dbExisted)
                {
                    var dbBackupRoot = Path.Combine(TxRoot, "ws_db");
                    Directory.CreateDirectory(dbBackupRoot);
                    dbBackupPath = Path.Combine(dbBackupRoot, $"{_mutatedWorkspaces.Count}_{wsId}.db.bak");
                    File.Copy(dbPath, dbBackupPath, overwrite: true);
                }

                var assetsDir = Path.Combine(fullDir, "assets");
                bool assetsDirExisted = Directory.Exists(assetsDir);
                HashSet<string>? initialAssetFiles = null;
                HashSet<string>? initialAssetDirs = null;
                if (assetsDirExisted)
                {
                    var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                    initialAssetFiles = Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories)
                        .Select(Path.GetFullPath)
                        .ToHashSet(comparer);
                    initialAssetDirs = Directory.EnumerateDirectories(assetsDir, "*", SearchOption.AllDirectories)
                        .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                        .ToHashSet(comparer);
                }

                _mutatedWorkspaces[fullDir] = new TrackedWorkspaceMutation(
                    fullDir, Existed: true, dbPath, dbExisted, dbBackupPath,
                    assetsDirExisted, initialAssetFiles, initialAssetDirs);
            }
        }

        public void TrackWorkspaceDeletion(string directory)
        {
            var fullDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            lock (_gate)
            {
                if (_deletedWorkspaces.ContainsKey(fullDir))
                    return;

                if (!Directory.Exists(fullDir))
                {
                    _deletedWorkspaces[fullDir] = new TrackedWorkspaceDeletion(fullDir, MovedBackupDirectory: null);
                    return;
                }

                ClearPoolsInDirectory(fullDir);
                var delRoot = Path.Combine(TxRoot, "ws_del");
                Directory.CreateDirectory(delRoot);
                var backupDir = Path.Combine(delRoot, _deletedWorkspaces.Count.ToString());
                MoveDirectoryAcrossVolumesSafe(fullDir, backupDir);
                _deletedWorkspaces[fullDir] = new TrackedWorkspaceDeletion(fullDir, backupDir);
            }
        }

        public void TrackDirectory(string directory)
        {
            var fullDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            lock (_gate)
            {
                if (_trackedDirs.ContainsKey(fullDir))
                    return;

                if (Directory.Exists(fullDir))
                {
                    ClearPoolsInDirectory(fullDir);
                    var backupDir = Path.Combine(TxRoot, "dirs", _trackedDirs.Count.ToString());
                    CopyDirectoryContents(fullDir, backupDir);
                    _trackedDirs[fullDir] = new TrackedDirectory(fullDir, Existed: true, backupDir);
                }
                else
                {
                    _trackedDirs[fullDir] = new TrackedDirectory(fullDir, Existed: false, BackupDirectory: null);
                }
            }
        }

        public void TrackFile(string filePath)
        {
            var fullPath = Path.GetFullPath(filePath);
            lock (_gate)
            {
                if (_trackedFiles.ContainsKey(fullPath))
                    return;

                if (File.Exists(fullPath))
                {
                    var backupRoot = Path.Combine(TxRoot, "files");
                    Directory.CreateDirectory(backupRoot);
                    var backupPath = Path.Combine(backupRoot, $"{_trackedFiles.Count}.bak");
                    File.Copy(fullPath, backupPath, overwrite: true);
                    _trackedFiles[fullPath] = new TrackedFile(fullPath, Existed: true, backupPath);
                }
                else
                {
                    _trackedFiles[fullPath] = new TrackedFile(fullPath, Existed: false, BackupPath: null);
                }
            }
        }

        public List<TrackedDirectory> GetTrackedDirectoriesSnapshot()
        {
            lock (_gate)
            {
                return [.. _trackedDirs.Values];
            }
        }

        public List<TrackedFile> GetTrackedFilesSnapshot()
        {
            lock (_gate)
            {
                return [.. _trackedFiles.Values];
            }
        }

        public List<TrackedWorkspaceMutation> GetMutatedWorkspacesSnapshot()
        {
            lock (_gate)
            {
                return [.. _mutatedWorkspaces.Values];
            }
        }

        public List<TrackedWorkspaceDeletion> GetDeletedWorkspacesSnapshot()
        {
            lock (_gate)
            {
                return [.. _deletedWorkspaces.Values];
            }
        }
    }

    private sealed class ScopeHandle(ChainTransactionManager owner, ActiveChainTransaction active, ActiveChainTransaction? previous) : IChainTransactionScope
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
