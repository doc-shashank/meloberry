using Meloberry.Application.AgentBridge;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class FileSystemAgentBridgeFileStore : IAgentBridgeFileStore
{
    public bool FileExists(string path) => File.Exists(path);

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(path, cancellationToken);

    public Task WriteAllTextAtomicAsync(string path, string content, CancellationToken cancellationToken = default) =>
        AtomicFileWriter.WriteUtf8Async(path, content, cancellationToken);
}
