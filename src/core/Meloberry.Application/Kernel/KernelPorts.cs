using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Kernel;

public interface IWorkingDirectoryProvider
{
    string GetCurrentDirectory();
    string NormalizeDirectoryPath(string? explicitPath);
    string ResolvePath(string path) => NormalizeDirectoryPath(path);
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
    string NewQuestionId();
    string NewDocumentId();
    string NewFigureId();
}

public interface IEngineCapabilityContributor
{
    IEnumerable<string> GetCapabilities();
}

public sealed class StaticEngineCapabilityContributor(params string[] capabilities) : IEngineCapabilityContributor
{
    public IEnumerable<string> GetCapabilities() => capabilities;
}

public sealed record HostMetadata(
    string ProductName,
    string ExecutableName,
    string Version,
    string Runtime,
    string AppName = "Meloberry",
    string RepositoryUrl = "https://github.com/doc-shashank/meloberry",
    IReadOnlyList<string>? Capabilities = null,
    string? InformationalVersion = null);

public interface IHostMetadataProvider { HostMetadata GetMetadata(); }

public interface IStoragePathProvider
{
    string AppDataDirectory { get; }
    string SessionsDirectory => Path.Combine(AppDataDirectory, "sessions");
    string UploadsDirectory => Path.Combine(AppDataDirectory, "uploads");
    string PdfCacheDirectory => Path.Combine(AppDataDirectory, "pdf_cache");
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

public interface ILocalWebServerHandle : IAsyncDisposable
{
    Uri BaseUrl { get; }
    Task Completion { get; }
}
