using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

internal sealed record TrackedDirectory(string FullDirectory, bool Existed, string? BackupDirectory);
internal sealed record TrackedFile(string FullPath, bool Existed, string? BackupPath);
internal sealed record TrackedWorkspaceMutation(
    string FullDirectory,
    bool Existed,
    string? DbPath,
    bool DbExisted,
    string? DbBackupPath,
    bool AssetsDirExisted,
    HashSet<string>? InitialAssetFiles,
    HashSet<string>? InitialAssetDirectories);
internal sealed record TrackedWorkspaceDeletion(string FullDirectory, string? MovedBackupDirectory);

/// <summary>
/// Holds tracked file, directory, and workspace snapshots for a single active transaction scope,
/// owns its exclusive <c>.tx.lock</c> handle, supports merging nested scopes into a parent scope,
/// and performs resilient rollback restoration.
/// </summary>
internal sealed class ActiveChainTransaction
{
    public const string LockFileName = ".tx.lock";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, TrackedDirectory> _trackedDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedFile> _trackedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedWorkspaceMutation> _mutatedWorkspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedWorkspaceDeletion> _deletedWorkspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly IKernelDiagnostics? _diagnostics;
    private FileStream? _lockStream;

    public ActiveChainTransaction(
        string txRoot,
        FileStream lockStream,
        bool appSettingsExisted,
        string? appSettingsBackupPath,
        IKernelDiagnostics? diagnostics = null)
    {
        TxRoot = txRoot;
        _lockStream = lockStream;
        AppSettingsExisted = appSettingsExisted;
        AppSettingsBackupPath = appSettingsBackupPath;
        _diagnostics = diagnostics;
    }

    public string TxRoot { get; }
    public bool AppSettingsExisted { get; }
    public string? AppSettingsBackupPath { get; }
    public bool Committed { get; set; }
    public bool RolledBack { get; set; }

    public void ReleaseLock()
    {
        var stream = Interlocked.Exchange(ref _lockStream, null);
        if (stream is null)
            return;

        try
        {
            stream.Dispose();
        }
        catch (Exception ex)
        {
            _diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(ActiveChainTransaction),
                $"Failed to dispose transaction lock handle in '{TxRoot}'.",
                ex);
        }
    }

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
            SqlitePoolCleaner.CheckpointWalIfPresent(dbPath, _diagnostics);
            SqlitePoolCleaner.ClearPoolForDatabase(dbPath);
            SqlitePoolCleaner.ClearPoolsInDirectory(fullDir, _diagnostics);

            bool dbExisted = File.Exists(dbPath);
            string? dbBackupPath = null;
            if (dbExisted)
            {
                var dbBackupRoot = Path.Combine(TxRoot, "ws_db");
                Directory.CreateDirectory(dbBackupRoot);
                dbBackupPath = Path.Combine(dbBackupRoot, $"{_mutatedWorkspaces.Count}_{wsId}.db.bak");
                FileIoRetry.CopyFileWithRetry(dbPath, dbBackupPath, overwrite: true);
            }

            var assetsDir = Path.Combine(fullDir, "assets");
            bool assetsDirExisted = Directory.Exists(assetsDir);
            HashSet<string>? initialAssetFiles = null;
            HashSet<string>? initialAssetDirs = null;
            if (assetsDirExisted)
            {
                var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                (initialAssetFiles, initialAssetDirs) = EnumerateNonReparseEntries(assetsDir, comparer);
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

            SqlitePoolCleaner.ClearPoolsInDirectory(fullDir, _diagnostics);
            var delRoot = Path.Combine(TxRoot, "ws_del");
            Directory.CreateDirectory(delRoot);
            var backupDir = Path.Combine(delRoot, _deletedWorkspaces.Count.ToString());
            FileIoRetry.MoveDirectoryAcrossVolumesWithRetry(fullDir, backupDir, _diagnostics);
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
                SqlitePoolCleaner.ClearPoolsInDirectory(fullDir, _diagnostics);
                var backupDir = Path.Combine(TxRoot, "dirs", _trackedDirs.Count.ToString());
                FileIoRetry.CopyDirectoryContentsWithRetry(fullDir, backupDir);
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
                FileIoRetry.CopyFileWithRetry(fullPath, backupPath, overwrite: true);
                _trackedFiles[fullPath] = new TrackedFile(fullPath, Existed: true, backupPath);
            }
            else
            {
                _trackedFiles[fullPath] = new TrackedFile(fullPath, Existed: false, BackupPath: null);
            }
        }
    }

    /// <summary>
    /// Migrates all tracked entries from this committed nested scope into <paramref name="parent"/>.
    /// Any path already tracked by <paramref name="parent"/> retains the parent's earlier baseline snapshot.
    /// </summary>
    public void MergeIntoParent(ActiveChainTransaction parent)
    {
        List<TrackedFile> childFiles;
        List<TrackedDirectory> childDirs;
        List<TrackedWorkspaceMutation> childMutations;
        List<TrackedWorkspaceDeletion> childDeletions;

        lock (_gate)
        {
            childFiles = [.. _trackedFiles.Values];
            childDirs = [.. _trackedDirs.Values];
            childMutations = [.. _mutatedWorkspaces.Values];
            childDeletions = [.. _deletedWorkspaces.Values];
        }

        lock (parent._gate)
        {
            foreach (var file in childFiles)
            {
                if (parent._trackedFiles.ContainsKey(file.FullPath))
                    continue;

                string? migratedBackup = null;
                if (file.Existed && !string.IsNullOrWhiteSpace(file.BackupPath) && File.Exists(file.BackupPath))
                {
                    var backupRoot = Path.Combine(parent.TxRoot, "files");
                    Directory.CreateDirectory(backupRoot);
                    migratedBackup = Path.Combine(backupRoot, $"merged_{Guid.NewGuid():N}.bak");
                    FileIoRetry.MoveFileWithRetry(file.BackupPath, migratedBackup, overwrite: true);
                }

                parent._trackedFiles[file.FullPath] = file with { BackupPath = migratedBackup };
            }

            foreach (var dir in childDirs)
            {
                if (parent._trackedDirs.ContainsKey(dir.FullDirectory))
                    continue;

                string? migratedBackup = null;
                if (dir.Existed && !string.IsNullOrWhiteSpace(dir.BackupDirectory) && Directory.Exists(dir.BackupDirectory))
                {
                    var dirsRoot = Path.Combine(parent.TxRoot, "dirs");
                    Directory.CreateDirectory(dirsRoot);
                    migratedBackup = Path.Combine(dirsRoot, $"merged_{Guid.NewGuid():N}");
                    FileIoRetry.MoveDirectoryAcrossVolumesWithRetry(dir.BackupDirectory, migratedBackup, _diagnostics);
                }

                parent._trackedDirs[dir.FullDirectory] = dir with { BackupDirectory = migratedBackup };
            }

            foreach (var ws in childMutations)
            {
                if (parent._mutatedWorkspaces.ContainsKey(ws.FullDirectory))
                    continue;

                string? migratedDbBackup = null;
                if (ws.DbExisted && !string.IsNullOrWhiteSpace(ws.DbBackupPath) && File.Exists(ws.DbBackupPath))
                {
                    var dbBackupRoot = Path.Combine(parent.TxRoot, "ws_db");
                    Directory.CreateDirectory(dbBackupRoot);
                    migratedDbBackup = Path.Combine(dbBackupRoot, $"merged_{Guid.NewGuid():N}.db.bak");
                    FileIoRetry.MoveFileWithRetry(ws.DbBackupPath, migratedDbBackup, overwrite: true);
                }

                parent._mutatedWorkspaces[ws.FullDirectory] = ws with { DbBackupPath = migratedDbBackup };
            }

            foreach (var delWs in childDeletions)
            {
                if (parent._deletedWorkspaces.ContainsKey(delWs.FullDirectory))
                    continue;

                string? migratedBackup = null;
                if (!string.IsNullOrWhiteSpace(delWs.MovedBackupDirectory) && Directory.Exists(delWs.MovedBackupDirectory))
                {
                    var delRoot = Path.Combine(parent.TxRoot, "ws_del");
                    Directory.CreateDirectory(delRoot);
                    migratedBackup = Path.Combine(delRoot, $"merged_{Guid.NewGuid():N}");
                    FileIoRetry.MoveDirectoryAcrossVolumesWithRetry(delWs.MovedBackupDirectory, migratedBackup, _diagnostics);
                }

                parent._deletedWorkspaces[delWs.FullDirectory] = delWs with { MovedBackupDirectory = migratedBackup };
            }
        }
    }

    public void RestoreAll(string appSettingsDbPath)
    {
        List<TrackedFile> trackedFiles;
        List<TrackedDirectory> trackedDirs;
        List<TrackedWorkspaceDeletion> deletedWorkspaces;
        List<TrackedWorkspaceMutation> mutatedWorkspaces;

        lock (_gate)
        {
            trackedFiles = [.. _trackedFiles.Values];
            trackedDirs = [.. _trackedDirs.Values];
            deletedWorkspaces = [.. _deletedWorkspaces.Values];
            mutatedWorkspaces = [.. _mutatedWorkspaces.Values];
        }

        SqlitePoolCleaner.ClearPoolForDatabase(appSettingsDbPath);
        foreach (var file in trackedFiles)
        {
            if (file.FullPath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                SqlitePoolCleaner.ClearPoolForDatabase(file.FullPath);
        }
        foreach (var dir in trackedDirs)
            SqlitePoolCleaner.ClearPoolsInDirectory(dir.FullDirectory, _diagnostics);
        foreach (var delWs in deletedWorkspaces)
            SqlitePoolCleaner.ClearPoolsInDirectory(delWs.FullDirectory, _diagnostics);
        foreach (var ws in mutatedWorkspaces)
        {
            if (!string.IsNullOrWhiteSpace(ws.DbPath))
                SqlitePoolCleaner.ClearPoolForDatabase(ws.DbPath);
            SqlitePoolCleaner.ClearPoolsInDirectory(ws.FullDirectory, _diagnostics);
        }

        foreach (var file in trackedFiles)
        {
            RunRestoreStep($"file '{file.FullPath}'", () =>
            {
                if (!file.Existed)
                {
                    FileIoRetry.TryDeleteFileWithRetry(file.FullPath, _diagnostics, nameof(ActiveChainTransaction));
                    return;
                }

                if (!string.IsNullOrWhiteSpace(file.BackupPath) && File.Exists(file.BackupPath))
                {
                    var parentDir = Path.GetDirectoryName(file.FullPath);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                        Directory.CreateDirectory(parentDir);
                    FileIoRetry.CopyFileWithRetry(file.BackupPath, file.FullPath, overwrite: true);
                }
            });
        }

        foreach (var dir in trackedDirs)
        {
            RunRestoreStep($"directory '{dir.FullDirectory}'", () =>
            {
                if (!dir.Existed)
                {
                    FileIoRetry.TryDeleteDirectoryWithRetry(dir.FullDirectory, _diagnostics, nameof(ActiveChainTransaction));
                    return;
                }

                Directory.CreateDirectory(dir.FullDirectory);
                FileIoRetry.ClearDirectoryContentsWithRetry(dir.FullDirectory, _diagnostics, nameof(ActiveChainTransaction));
                if (!string.IsNullOrWhiteSpace(dir.BackupDirectory) && Directory.Exists(dir.BackupDirectory))
                    FileIoRetry.CopyDirectoryContentsWithRetry(dir.BackupDirectory, dir.FullDirectory);
            });
        }

        foreach (var delWs in deletedWorkspaces)
        {
            RunRestoreStep($"deleted workspace '{delWs.FullDirectory}'", () =>
            {
                if (!string.IsNullOrWhiteSpace(delWs.MovedBackupDirectory) && Directory.Exists(delWs.MovedBackupDirectory))
                {
                    if (Directory.Exists(delWs.FullDirectory))
                        FileIoRetry.TryDeleteDirectoryWithRetry(delWs.FullDirectory, _diagnostics, nameof(ActiveChainTransaction));
                    var parentDir = Path.GetDirectoryName(delWs.FullDirectory);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                        Directory.CreateDirectory(parentDir);
                    FileIoRetry.MoveDirectoryAcrossVolumesWithRetry(delWs.MovedBackupDirectory, delWs.FullDirectory, _diagnostics);
                }
            });
        }

        var deletedWorkspacePaths = new HashSet<string>(
            deletedWorkspaces.Select(d => d.FullDirectory),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var ws in mutatedWorkspaces)
        {
            RunRestoreStep($"workspace '{ws.FullDirectory}'", () =>
            {
                if (!ws.Existed)
                {
                    if (!deletedWorkspacePaths.Contains(ws.FullDirectory))
                        FileIoRetry.TryDeleteDirectoryWithRetry(ws.FullDirectory, _diagnostics, nameof(ActiveChainTransaction));
                    return;
                }

                Directory.CreateDirectory(ws.FullDirectory);
                if (!string.IsNullOrWhiteSpace(ws.DbPath))
                {
                    SqlitePoolCleaner.DeleteSqliteSidecars(ws.DbPath, _diagnostics);
                    if (ws.DbExisted && !string.IsNullOrWhiteSpace(ws.DbBackupPath) && File.Exists(ws.DbBackupPath))
                        FileIoRetry.CopyFileWithRetry(ws.DbBackupPath, ws.DbPath, overwrite: true);
                    else if (!ws.DbExisted)
                        FileIoRetry.TryDeleteFileWithRetry(ws.DbPath, _diagnostics, nameof(ActiveChainTransaction));
                }

                var assetsDir = Path.Combine(ws.FullDirectory, "assets");
                if (ws.AssetsDirExisted)
                {
                    if (Directory.Exists(assetsDir))
                    {
                        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                        var (currentFiles, currentDirs) = EnumerateNonReparseEntries(assetsDir, comparer);

                        foreach (var fullFile in currentFiles)
                        {
                            if (ws.InitialAssetFiles is null || !ws.InitialAssetFiles.Contains(fullFile))
                                FileIoRetry.TryDeleteFileWithRetry(fullFile, _diagnostics, nameof(ActiveChainTransaction));
                        }

                        foreach (var fullSubDir in currentDirs.OrderByDescending(d => d.Length))
                        {
                            if ((ws.InitialAssetDirectories is null || !ws.InitialAssetDirectories.Contains(fullSubDir)) &&
                                Directory.Exists(fullSubDir) &&
                                !Directory.EnumerateFileSystemEntries(fullSubDir).Any())
                            {
                                FileIoRetry.TryDeleteDirectoryWithRetry(fullSubDir, _diagnostics, nameof(ActiveChainTransaction));
                            }
                        }
                    }
                }
                else if (Directory.Exists(assetsDir))
                {
                    FileIoRetry.TryDeleteDirectoryWithRetry(assetsDir, _diagnostics, nameof(ActiveChainTransaction));
                }
            });
        }

        RunRestoreStep($"app settings database '{appSettingsDbPath}'", () =>
        {
            SqlitePoolCleaner.DeleteSqliteSidecars(appSettingsDbPath, _diagnostics);
            if (AppSettingsExisted && !string.IsNullOrWhiteSpace(AppSettingsBackupPath) && File.Exists(AppSettingsBackupPath))
            {
                var appDir = Path.GetDirectoryName(appSettingsDbPath);
                if (!string.IsNullOrWhiteSpace(appDir))
                    Directory.CreateDirectory(appDir);
                FileIoRetry.CopyFileWithRetry(AppSettingsBackupPath, appSettingsDbPath, overwrite: true);
            }
            else if (!AppSettingsExisted && File.Exists(appSettingsDbPath))
            {
                FileIoRetry.TryDeleteFileWithRetry(appSettingsDbPath, _diagnostics, nameof(ActiveChainTransaction));
            }
        });
    }

    private static (HashSet<string> Files, HashSet<string> Directories) EnumerateNonReparseEntries(
        string rootDir,
        StringComparer comparer)
    {
        var files = new HashSet<string>(comparer);
        var dirs = new HashSet<string>(comparer);
        if (!Directory.Exists(rootDir) || IsReparsePoint(rootDir))
            return (files, dirs);

        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(rootDir));

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            IEnumerable<string> childFiles;
            try { childFiles = Directory.EnumerateFiles(current); }
            catch { childFiles = []; }

            foreach (var f in childFiles)
            {
                if (IsReparsePoint(f)) continue;
                files.Add(Path.GetFullPath(f));
            }

            IEnumerable<string> childDirs;
            try { childDirs = Directory.EnumerateDirectories(current); }
            catch { childDirs = []; }

            foreach (var d in childDirs)
            {
                if (IsReparsePoint(d)) continue;
                var fullD = Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (dirs.Add(fullD))
                    stack.Push(fullD);
            }
        }

        return (files, dirs);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private void RunRestoreStep(string label, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _diagnostics?.Record(
                KernelDiagnosticSeverity.Error,
                nameof(ActiveChainTransaction),
                $"Rollback restoration failed for {label}.",
                ex);
        }
    }
}
