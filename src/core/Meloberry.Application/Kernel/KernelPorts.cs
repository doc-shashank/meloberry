using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Kernel;

public interface IWorkingDirectoryProvider
{
    string GetCurrentDirectory();
    string NormalizeDirectoryPath(string? explicitPath);
    bool DirectoryExists(string path);
    bool FileExists(string path);
}

public interface IMutableWorkingDirectoryProvider : IWorkingDirectoryProvider
{
    string ActiveDirectory { get; }
    Result<string> SetActiveDirectory(string directoryPath);
}

public interface IIdGenerator
{
    string NewSessionId();
    string NewComponentId();
    string NewArticleBlockId();
    string NewQuizId();
    string NewQuestionId();
}

public static class EngineCapabilities
{
    public static readonly IReadOnlyList<string> All =
    [
        "get.view.spec",
        "get.path.dir",
        "patch.component.links",
        "patch.case.declarative",
        "spec.icons",
        "spec.nested",
        "pkg.import.metadata",
        "batch.atomic",
        "spec.linkTopic",
        "spec.modeGroups",
        "spec.markdownTemplates",
        "reorg.crossComponentMove",
        "reorg.positionalInsert",
        "reorg.clone",
        "reorg.batchReorder",
        "asset.cli",
        "scaffold.cli",
        "preset.mbypreset",
        "markdown.roundTrip",
        "prime.agentsMd",
        "build.allThemes",
        "build.signal",
        "ls.web",
        "analyze.ingest",
        "draft",
        "preset",
        "prime.prompt",
        "check.readiness",
        "asset.markdown",
        "signal.draftUpdated",
        "draft.batch",
        "draft.sync"
    ];
}

public sealed record HostMetadata(
    string ProductName,
    string ExecutableName,
    string Version,
    string Runtime,
    string AppName = "Meloberry",
    string RepositoryUrl = "https://github.com/doc-shashank/meloberry-cli/",
    IReadOnlyList<string>? Capabilities = null,
    string? InformationalVersion = null);

public interface IHostMetadataProvider { HostMetadata GetMetadata(); }

public interface IStoragePathProvider
{
    string AppDataDirectory { get; }
}

public interface ISignalPolicy
{
    bool IsAutoSignalEnabled { get; }
    string? DefaultSignalDirectory { get; }
}

public sealed class DefaultSignalPolicy(bool isAutoSignalEnabled = false, string? defaultSignalDirectory = null) : ISignalPolicy
{
    public bool IsAutoSignalEnabled { get; } = isAutoSignalEnabled;
    public string? DefaultSignalDirectory { get; } = defaultSignalDirectory;
}

public interface IChainTransactionScope : IDisposable
{
    void Commit();
    void Rollback();
}

public interface IChainTransactionManager
{
    IChainTransactionScope Begin();
    void NotifyWorkspaceMutating(string storageDirectory) { }
    void NotifyDirectoryMutating(string directory) { }
    void BackupFileForRollback(string filePath) { }
}

public interface IStoredAssetVerifier
{
    Task<Result> VerifyStoredAssetAsync(
        string workspaceStorageDirectory,
        string relativeAssetPath,
        CancellationToken cancellationToken = default);
}
