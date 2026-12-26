using System.Security.Cryptography;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

public sealed class FileContentInspector(ChainTransactionManager? transactionManager = null) : IContentInspector
{
    private async Task<Result<CopiedAssetResult>> ResolveImageInputAsync(
        string valueOrPath, string workspaceStorageDirectory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(valueOrPath) || !File.Exists(valueOrPath))
            return new Error("File.NotFound", $"File '{valueOrPath}' was not found.", ErrorType.NotFound);

        await using var fs = new FileStream(
            valueOrPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (fs.Length == 0)
            return new Error("File.Empty", $"File '{valueOrPath}' is empty.", ErrorType.Validation);

        var headerBuf = new byte[MediaFileProbe.HeaderProbeBytes];
        int headerLen = await MediaFileProbe.ReadHeaderBytesAsync(fs, headerBuf, cancellationToken);
        if (MediaFileProbe.TryDetectRasterImageExtension(headerBuf.AsSpan(0, headerLen), out var rasterExt))
        {
            if (!MediaFileProbe.TryValidateRasterImageFile(valueOrPath, rasterExt, out _, out _))
                return new Error("File.InvalidImage", $"File '{valueOrPath}' is a corrupt or truncated {rasterExt} image.", ErrorType.Validation);

            var (relativeAsset, alreadyExisted) = await CopyRasterStreamToAssetsAsync(fs, valueOrPath, rasterExt, workspaceStorageDirectory, cancellationToken);
            return new CopiedAssetResult(relativeAsset, alreadyExisted);
        }

        fs.Position = 0;
        var bytes = new byte[fs.Length];
        await fs.ReadExactlyAsync(bytes, cancellationToken);

        if (MediaFileProbe.TryDetectImageExtension(bytes, out var imageExt))
        {
            var (relativeAsset, alreadyExisted) = await CopyImageBytesToAssetsAsync(bytes, valueOrPath, imageExt, workspaceStorageDirectory, cancellationToken);
            return new CopiedAssetResult(relativeAsset, alreadyExisted);
        }

        return new Error("File.InvalidImage", $"File '{valueOrPath}' is not a supported or safe image (PNG, JPEG, GIF, WebP, BMP, sanitized SVG).", ErrorType.Validation);
    }

    public async Task<Result<string>> CopyAndVerifyImageAsync(string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default)
    {
        var result = await ResolveImageInputAsync(sourceImagePath, workspaceStorageDirectory, cancellationToken);
        return result.IsSuccess ? result.Value.RelativeAssetPath : result.Error!;
    }

    public Task<Result<CopiedAssetResult>> CopyAndVerifyImageWithStatusAsync(string sourceImagePath, string workspaceStorageDirectory, CancellationToken cancellationToken = default) =>
        ResolveImageInputAsync(sourceImagePath, workspaceStorageDirectory, cancellationToken);

    public async Task<Result<CopiedAssetResult>> CopyVerifiedVaultImageAsync(
        string vaultFilePath,
        string preferredDisplayName,
        string sha256,
        string workspaceStorageDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(vaultFilePath) || !File.Exists(vaultFilePath))
            return new Error("File.NotFound", $"Vault file '{vaultFilePath}' was not found.", ErrorType.NotFound);

        if (string.IsNullOrWhiteSpace(sha256) || sha256.Length < 8)
            return await ResolveImageInputAsync(vaultFilePath, workspaceStorageDirectory, cancellationToken);

        var ext = Path.GetExtension(vaultFilePath).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        if (!ext.StartsWith('.')) ext = "." + ext;

        transactionManager?.NotifyWorkspaceMutating(workspaceStorageDirectory);
        var assetsDir = Path.Combine(workspaceStorageDirectory, "assets");
        Directory.CreateDirectory(assetsDir);

        var hash8 = sha256.Trim().ToLowerInvariant()[..8];
        var fileName = MediaFileProbe.BuildCanonicalAssetFileName(preferredDisplayName, hash8, ext);
        var destinationPath = Path.Combine(assetsDir, fileName);

        bool existed = File.Exists(destinationPath);
        if (!existed)
        {
            transactionManager?.BackupFileForRollback(destinationPath);
            await using var src = new FileStream(vaultFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await src.CopyToAsync(dst, 81920, cancellationToken);
        }

        return new CopiedAssetResult(Path.Combine("assets", fileName).Replace('\\', '/'), existed);
    }

    public async Task<Result<CopiedAssetResult>> CopyAndVerifyMarkdownNoteWithStatusAsync(
        string sourceMarkdownPath,
        string workspaceStorageDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceMarkdownPath) || !File.Exists(sourceMarkdownPath))
            return new Error("File.NotFound", $"File '{sourceMarkdownPath}' was not found.", ErrorType.NotFound);

        var ext = Path.GetExtension(sourceMarkdownPath);
        if (!string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase))
        {
            return new Error("File.InvalidMarkdown", $"File '{sourceMarkdownPath}' must have a '.md' or '.markdown' extension.", ErrorType.Validation);
        }

        var info = new FileInfo(sourceMarkdownPath);
        if (info.Length == 0)
            return new Error("File.Empty", $"File '{sourceMarkdownPath}' is empty.", ErrorType.Validation);

        if (info.Length > MediaFileProbe.MaxMarkdownNoteBytes)
            return new Error("File.TooLarge", $"Markdown file '{sourceMarkdownPath}' exceeds the 10 MB size limit.", ErrorType.Validation);

        var bytes = await File.ReadAllBytesAsync(sourceMarkdownPath, cancellationToken);
        if (!MediaFileProbe.TryDecodeStrictUtf8Text(bytes, out _))
            return new Error("File.InvalidMarkdown", $"File '{sourceMarkdownPath}' is not valid UTF-8 Markdown text.", ErrorType.Validation);

        var notesDir = Path.Combine(workspaceStorageDirectory, "notes");
        Directory.CreateDirectory(notesDir);

        var hash8 = Convert.ToHexStringLower(SHA256.HashData(bytes))[..8];
        var fileName = MediaFileProbe.BuildCanonicalAssetFileName(sourceMarkdownPath, hash8, ".md", defaultStem: "note");
        var destPath = Path.Combine(notesDir, fileName);

        bool existed = File.Exists(destPath);
        if (!existed)
        {
            transactionManager?.BackupFileForRollback(destPath);
            await File.WriteAllBytesAsync(destPath, bytes, cancellationToken);
        }

        return new CopiedAssetResult(Path.Combine("notes", fileName).Replace('\\', '/'), existed);
    }

    public async Task<Result> VerifyStoredAssetAsync(string workspaceStorageDirectory, string relativeAssetPath, CancellationToken cancellationToken = default)
    {
        if (!PathConfinement.TryResolveInside(workspaceStorageDirectory, relativeAssetPath, out var fullPath))
            return new Error("Asset.InvalidPath", $"Invalid or escaping asset path: '{relativeAssetPath}'.", ErrorType.Validation);

        if (!File.Exists(fullPath))
            return new Error("Asset.NotFound", $"Image file does not exist: '{fullPath}'.", ErrorType.NotFound);

        await using var fs = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (fs.Length == 0)
            return new Error("Asset.CorruptOrInvalid", $"Image file '{fullPath}' failed magic-byte image verification.", ErrorType.Validation);

        var headerBuf = new byte[MediaFileProbe.HeaderProbeBytes];
        int headerLen = await MediaFileProbe.ReadHeaderBytesAsync(fs, headerBuf, cancellationToken);
        var headerSpan = headerBuf.AsSpan(0, headerLen);

        if (MediaFileProbe.TryDetectRasterImageExtension(headerSpan, out var rasterExt))
        {
            if (!MediaFileProbe.TryValidateRasterImageFile(fullPath, rasterExt, out _, out _))
                return new Error("Asset.CorruptOrInvalid", $"Image file '{fullPath}' is corrupt or truncated.", ErrorType.Validation);
            return Result.Success();
        }

        if (MediaFileProbe.CouldBeSvgHeader(headerSpan))
        {
            fs.Position = 0;
            var fullBytes = new byte[fs.Length];
            await fs.ReadExactlyAsync(fullBytes, cancellationToken);
            if (MediaFileProbe.TryDetectImageExtension(fullBytes, out _))
                return Result.Success();
        }

        return new Error("Asset.CorruptOrInvalid", $"Image file '{fullPath}' failed magic-byte image verification.", ErrorType.Validation);
    }

    internal static bool TryDetectRasterImageExtension(ReadOnlySpan<byte> bytes, out string extension) =>
        MediaFileProbe.TryDetectRasterImageExtension(bytes, out extension);

    internal static bool TryDetectImageExtension(ReadOnlySpan<byte> bytes, out string extension) =>
        MediaFileProbe.TryDetectImageExtension(bytes, out extension);

    private async Task<(string RelativePath, bool AlreadyExisted)> CopyRasterStreamToAssetsAsync(
        FileStream sourceStream, string originalPath, string canonicalExtension, string workspaceStorageDirectory, CancellationToken cancellationToken)
    {
        transactionManager?.NotifyWorkspaceMutating(workspaceStorageDirectory);
        var assetsDir = Path.Combine(workspaceStorageDirectory, "assets");
        Directory.CreateDirectory(assetsDir);

        sourceStream.Position = 0;
        var hashBytes = await SHA256.HashDataAsync(sourceStream, cancellationToken);
        var hash8 = Convert.ToHexStringLower(hashBytes)[..8];
        var fileName = MediaFileProbe.BuildCanonicalAssetFileName(originalPath, hash8, canonicalExtension);
        var destinationPath = Path.Combine(assetsDir, fileName);

        bool existed = File.Exists(destinationPath);
        if (!existed)
        {
            transactionManager?.BackupFileForRollback(destinationPath);
            sourceStream.Position = 0;
            await using var dst = new FileStream(
                destinationPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await sourceStream.CopyToAsync(dst, 81920, cancellationToken);
        }

        return (Path.Combine("assets", fileName).Replace('\\', '/'), existed);
    }

    private async Task<(string RelativePath, bool AlreadyExisted)> CopyImageBytesToAssetsAsync(
        byte[] bytes, string originalPath, string canonicalExtension, string workspaceStorageDirectory, CancellationToken cancellationToken)
    {
        transactionManager?.NotifyWorkspaceMutating(workspaceStorageDirectory);
        var assetsDir = Path.Combine(workspaceStorageDirectory, "assets");
        Directory.CreateDirectory(assetsDir);

        var hash8 = Convert.ToHexStringLower(SHA256.HashData(bytes))[..8];
        var fileName = MediaFileProbe.BuildCanonicalAssetFileName(originalPath, hash8, canonicalExtension);
        var destinationPath = Path.Combine(assetsDir, fileName);
        bool existed = File.Exists(destinationPath);
        if (!existed)
        {
            transactionManager?.BackupFileForRollback(destinationPath);
            await File.WriteAllBytesAsync(destinationPath, bytes, cancellationToken);
        }

        return (Path.Combine("assets", fileName).Replace('\\', '/'), existed);
    }
}
