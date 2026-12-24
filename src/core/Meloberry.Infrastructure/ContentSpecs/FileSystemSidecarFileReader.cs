using Meloberry.Application.ContentSpecs;

namespace Meloberry.Infrastructure.ContentSpecs;

public sealed class FileSystemSidecarFileReader : ISidecarFileReader
{
    public bool FileExists(string fullPath) => File.Exists(fullPath);

    public long GetFileLength(string fullPath) => new FileInfo(fullPath).Length;

    public Task<string> ReadAllTextAsync(string fullPath, CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(fullPath, cancellationToken);
}
