using System.Security.Cryptography;

namespace Meloberry.Infrastructure.LiveSync;

/// <summary>
/// Tracks <c>.meloberry/draft.json</c> SHA-256 content hashes to detect direct external
/// edits while suppressing echoes from GUI writes and signal-backed updates.
/// </summary>
internal sealed class DraftFileChangeDetector
{
    private string? _lastDraftHash;

    public void Reset() => _lastDraftHash = null;

    public void SeedFromDisk(string draftPath, CancellationToken cancellationToken) =>
        _lastDraftHash = ComputeHashWithRetry(draftPath, cancellationToken);

    public void UpdateLastKnownHash(string? hash)
    {
        if (!string.IsNullOrWhiteSpace(hash))
            _lastDraftHash = hash;
    }

    public bool TryAcceptChangedHash(string? nextHash)
    {
        if (string.IsNullOrWhiteSpace(nextHash) || string.Equals(_lastDraftHash, nextHash, StringComparison.Ordinal))
            return false;

        _lastDraftHash = nextHash;
        return true;
    }

    public static string? ComputeHashWithRetry(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;

        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
                return null;

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Convert.ToHexString(SHA256.HashData(fs));
            }
            catch (IOException) when (attempt < 5)
            {
                if (WorkspaceEventLogTailer.WaitForRetry(cancellationToken))
                    return null;
            }
            catch
            {
                return null;
            }
        }

        return null;
    }
}
