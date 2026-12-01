using Meloberry.Application.Abstractions;

namespace Meloberry.Infrastructure.Services;

public sealed class ViewerSessionManager : IViewerSessionManager
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ILocalWebServerHandle? _activeHandle;
    private string? _activeEphemeralDir;
    private ViewerSessionInfo? _activeSession;
    private int _disposed;

    public ViewerSessionInfo? ActiveSession => Volatile.Read(ref _activeSession);

    public async Task<ViewerSessionInfo> SetActiveAsync(
        ILocalWebServerHandle serverHandle,
        ViewerSessionInfo sessionInfo,
        string? ephemeralTempDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serverHandle);
        ArgumentNullException.ThrowIfNull(sessionInfo);

        ILocalWebServerHandle? previousHandle;
        string? previousTempDir;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            previousHandle = _activeHandle;
            previousTempDir = _activeEphemeralDir;

            _activeHandle = serverHandle;
            _activeEphemeralDir = string.IsNullOrWhiteSpace(ephemeralTempDirectory) ? null : Path.GetFullPath(ephemeralTempDirectory);
            Volatile.Write(ref _activeSession, sessionInfo);
        }
        finally
        {
            _gate.Release();
        }

        await CleanupSessionResourcesAsync(previousHandle, previousTempDir).ConfigureAwait(false);
        return sessionInfo;
    }

    public async Task<bool> CloseAsync(CancellationToken cancellationToken = default)
    {
        ILocalWebServerHandle? previousHandle;
        string? previousTempDir;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_activeHandle is null && _activeEphemeralDir is null && _activeSession is null)
                return false;

            previousHandle = _activeHandle;
            previousTempDir = _activeEphemeralDir;
            _activeHandle = null;
            _activeEphemeralDir = null;
            Volatile.Write(ref _activeSession, null);
        }
        finally
        {
            _gate.Release();
        }

        await CleanupSessionResourcesAsync(previousHandle, previousTempDir).ConfigureAwait(false);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        ILocalWebServerHandle? previousHandle;
        string? previousTempDir;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            previousHandle = _activeHandle;
            previousTempDir = _activeEphemeralDir;
            _activeHandle = null;
            _activeEphemeralDir = null;
            Volatile.Write(ref _activeSession, null);
        }
        finally
        {
            _gate.Release();
        }

        await CleanupSessionResourcesAsync(previousHandle, previousTempDir).ConfigureAwait(false);
        _gate.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private static async Task CleanupSessionResourcesAsync(ILocalWebServerHandle? handle, string? ephemeralDir)
    {
        if (handle is not null)
        {
            try
            {
                await handle.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(ephemeralDir) && Directory.Exists(ephemeralDir))
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Directory.Delete(ephemeralDir, recursive: true);
                    break;
                }
                catch when (attempt < 2)
                {
                    await Task.Delay(50).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
            }
        }
    }
}
