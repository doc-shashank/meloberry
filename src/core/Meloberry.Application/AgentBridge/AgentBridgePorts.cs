namespace Meloberry.Application.AgentBridge;

public interface ICliExecutableResolver
{
    string? ResolveCliExecutablePath();
}

public interface IAgentBridgeFileStore
{
    bool FileExists(string path);
    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default);
    Task WriteAllTextAtomicAsync(string path, string content, CancellationToken cancellationToken = default);
}

public interface ICliCommandCatalog
{
    IReadOnlyList<string> Verbs { get; }
}
