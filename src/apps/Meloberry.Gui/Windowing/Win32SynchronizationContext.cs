using System.Collections.Concurrent;
using System.Diagnostics;

namespace Meloberry.Gui.Windowing;

public sealed class Win32SynchronizationContext(nint hwnd) : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly object _closeGate = new();
    private bool _closed;

    public nint Hwnd => hwnd;
    public bool IsClosed => Volatile.Read(ref _closed);

    public void MarkClosed()
    {
        lock (_closeGate)
        {
            if (_closed) return;
            _closed = true;
            Monitor.PulseAll(_closeGate);
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        _ = TryPost(d, state);
    }

    private bool TryPost(SendOrPostCallback d, object? state)
    {
        if (hwnd == 0 || Volatile.Read(ref _closed))
            return false;

        _queue.Enqueue((d, state));
        return NativeMethods.PostMessageW(hwnd, NativeMethods.WM_APP_INVOKE, 0, 0);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (Current == this)
        {
            d(state);
            return;
        }

        lock (_closeGate)
        {
            if (_closed || hwnd == 0)
                throw new InvalidOperationException("Cannot invoke synchronously on a closed Win32 window.");
        }

        bool completed = false;
        Exception? captured = null;
        if (!TryPost(_ =>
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
                lock (_closeGate)
                {
                    completed = true;
                    Monitor.PulseAll(_closeGate);
                }
            }
        }, null))
        {
            throw new InvalidOperationException("Failed to post synchronous callback to the Win32 window.");
        }

        lock (_closeGate)
        {
            while (!completed && !_closed)
                Monitor.Wait(_closeGate);

            if (!completed)
                throw new InvalidOperationException("The Win32 window closed before the synchronous callback completed.");
        }

        if (captured is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
    }

    public void DrainPending()
    {
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                item.Callback(item.State);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Win32SynchronizationContext] Unhandled exception in posted UI callback: {ex}");
            }
        }
    }

    public override SynchronizationContext CreateCopy() => this;
}
