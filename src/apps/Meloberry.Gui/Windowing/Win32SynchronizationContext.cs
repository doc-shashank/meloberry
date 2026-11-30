using System.Collections.Concurrent;

namespace Meloberry.Gui.Windowing;

public sealed class Win32SynchronizationContext(nint hwnd) : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

    public nint Hwnd => hwnd;

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        _queue.Enqueue((d, state));
        if (hwnd != 0)
            _ = NativeMethods.PostMessageW(hwnd, NativeMethods.WM_APP_INVOKE, 0, 0);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (Current == this)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim(false);
        Exception? captured = null;
        Post(_ =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                done.Set();
            }
        }, null);

        done.Wait();
        if (captured is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
    }

    public void DrainPending()
    {
        while (_queue.TryDequeue(out var item))
            item.Callback(item.State);
    }

    public override SynchronizationContext CreateCopy() => this;
}
