using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Meloberry.Gui.Bridge;

namespace Meloberry.Gui.Windowing;

public sealed class Win32Window : IShellWindowBridge, IDisposable
{
    internal const string WindowClassName = "MeloberryGuiHostWindowClass";
    internal const int MaxWorkspaceHandoffBytes = 64 * 1024;
    internal static readonly nint WorkspaceHandoffCopyDataToken = new(0x4D425901);
    private static readonly ConcurrentDictionary<nint, Win32Window> ActiveWindows = new();
    private static readonly ConcurrentDictionary<string, byte> RegisteredClasses = new(StringComparer.Ordinal);

    [ThreadStatic]
    private static Win32Window? _creatingWindow;

    private readonly bool _borderlessChrome;
    private nint _backgroundBrush;
    private bool _disposed;
    private bool _lastMaximized;

    public nint Hwnd { get; private set; }
    public Win32SynchronizationContext SyncContext { get; private set; } = null!;
    public bool IsMaximized => Hwnd != 0 && NativeMethods.IsZoomed(Hwnd);

    public event Action<int, int>? Resized;
    public event Action<bool>? MaximizedStateChanged;
    public event Action<string>? WorkspaceHandoffRequested;
    public event Action? Closed;

    public Win32Window(string title, int width = 1280, int height = 820, bool borderlessChrome = false, string? windowClassName = null)
    {
        var effectiveClassName = string.IsNullOrWhiteSpace(windowClassName) ? WindowClassName : windowClassName.Trim();
        _borderlessChrome = borderlessChrome;
        // Default Berry surface color (BGR 0xF9F6FD -> RGB #FDF6F9) to avoid a dark flash on light themes before WebView2 boots.
        _backgroundBrush = NativeMethods.CreateSolidBrush(0x00F9F6FD);
        NativeMethods.TryEnablePerMonitorDpiAwareness();

        nint hInstance = NativeMethods.GetModuleHandleW(null);
        EnsureClassRegistered(hInstance, effectiveClassName);

        _creatingWindow = this;
        try
        {
            Hwnd = NativeMethods.CreateWindowExW(
                NativeMethods.WS_EX_APPWINDOW,
                effectiveClassName,
                title,
                NativeMethods.WS_OVERLAPPEDWINDOW,
                NativeMethods.CW_USEDEFAULT,
                NativeMethods.CW_USEDEFAULT,
                width,
                height,
                0,
                0,
                hInstance,
                0);
        }
        finally
        {
            _creatingWindow = null;
        }

        if (Hwnd == 0)
        {
            if (_backgroundBrush != 0)
                _ = NativeMethods.DeleteObject(_backgroundBrush);
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create Win32 host window.");
        }

        ActiveWindows[Hwnd] = this;
        SyncContext = new Win32SynchronizationContext(Hwnd);
        // Align initial DWM light/dark mode with the light Berry surface brush to avoid a dark frame flash on boot.
        NativeMethods.TryApplyMicaChrome(Hwnd, dark: false);

        if (_borderlessChrome)
        {
            NativeMethods.TryExtendFrameIntoClientArea(Hwnd);
            _ = NativeMethods.SetWindowPos(Hwnd, 0, 0, 0, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }
    }

    public void Show(bool maximized = true)
    {
        _ = NativeMethods.ShowWindow(Hwnd, maximized ? NativeMethods.SW_MAXIMIZE : NativeMethods.SW_SHOW);
        _lastMaximized = IsMaximized;
        _ = NativeMethods.UpdateWindow(Hwnd);
    }

    public (int Width, int Height) GetClientSize()
    {
        if (Hwnd == 0 || !NativeMethods.GetClientRect(Hwnd, out var rect))
            return (0, 0);

        return (Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
    }

    public int GetResizeBorderThickness()
    {
        if (!_borderlessChrome || Hwnd == 0 || NativeMethods.IsZoomed(Hwnd))
            return 0;

        uint dpi = NativeMethods.GetDpiForWindow(Hwnd);
        if (dpi == 0) dpi = 96;
        return Math.Max(6, (int)Math.Round(6.0 * dpi / 96.0));
    }

    public int GetWebViewInset()
    {
        if (!_borderlessChrome || Hwnd == 0 || NativeMethods.IsZoomed(Hwnd))
            return 0;

        uint dpi = NativeMethods.GetDpiForWindow(Hwnd);
        if (dpi == 0) dpi = 96;
        return Math.Max(3, (int)Math.Round(4.0 * dpi / 96.0));
    }

    public void RunMessageLoop()
    {
        while (NativeMethods.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            _ = NativeMethods.TranslateMessage(in msg);
            _ = NativeMethods.DispatchMessageW(in msg);
        }
    }

    public void Minimize()
    {
        if (Hwnd != 0)
            _ = NativeMethods.ShowWindow(Hwnd, NativeMethods.SW_MINIMIZE);
    }

    public bool ToggleMaximize()
    {
        if (Hwnd == 0) return false;
        bool currentlyMaximized = NativeMethods.IsZoomed(Hwnd);
        _ = NativeMethods.ShowWindow(Hwnd, currentlyMaximized ? NativeMethods.SW_RESTORE : NativeMethods.SW_MAXIMIZE);
        return NativeMethods.IsZoomed(Hwnd);
    }

    public void Close()
    {
        if (Hwnd != 0)
            _ = NativeMethods.PostMessageW(Hwnd, NativeMethods.WM_CLOSE, 0, 0);
    }

    public void ShowErrorDialog(string title, string message) =>
        NativeMethods.ShowErrorMessageBox(Hwnd, title, message);

    public void BeginDragMove()
    {
        if (Hwnd == 0) return;
        // Guard against a mouse button that was already released during async RPC dispatch.
        if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0)
            return;

        nint lParam = 0;
        if (NativeMethods.GetCursorPos(out var pt))
        {
            lParam = (nint)(uint)(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF));
        }

        _ = NativeMethods.ReleaseCapture();
        _ = NativeMethods.SendMessageW(Hwnd, NativeMethods.WM_NCLBUTTONDOWN, (nuint)NativeMethods.HTCAPTION, lParam);
    }

    public void SetTheme(string theme)
    {
        if (Hwnd == 0 || _disposed) return;

        var normalized = (theme ?? string.Empty).Trim().ToLowerInvariant();
        // COLORREF is 0x00BBGGRR matching each theme's --surface / --bg edge color.
        uint bgr = normalized switch
        {
            "dark" => 0x00241B18,  // #181B24
            "light" => 0x00FAF8F6, // #F6F8FA
            "paper" => 0x00E9F3F7, // #F7F3E9
            _ => 0x00F9F6FD        // #FDF6F9 (berry)
        };
        bool isDark = normalized == "dark";

        var nextBrush = NativeMethods.CreateSolidBrush(bgr);
        if (nextBrush != 0)
        {
            var prevBrush = _backgroundBrush;
            _backgroundBrush = nextBrush;
            if (prevBrush != 0)
                _ = NativeMethods.DeleteObject(prevBrush);
        }

        NativeMethods.TrySetDarkMode(Hwnd, isDark);
        _ = NativeMethods.InvalidateRect(Hwnd, 0, bErase: true);
    }

    public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) =>
        NativeMethods.ShowOpenFileDialog(Hwnd, title, filter, initialDirectory);

    public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) =>
        NativeMethods.ShowSaveFileDialog(Hwnd, title, filter, defaultFileName, initialDirectory);

    public static string? ResolveSaveDialogDefaultExtension(string? defaultFileName, string? filter) =>
        NativeMethods.ExtractDefaultExtension(defaultFileName, filter);

    public string? ShowFolderDialog(string? title) =>
        NativeMethods.ShowFolderBrowserDialog(Hwnd, title);

    public bool OpenInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch
        {
            return false;
        }

        if (File.Exists(fullPath))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
                {
                    UseShellExecute = true
                });
                return proc is not null;
            }
            catch
            {
                return false;
            }
        }

        if (Directory.Exists(fullPath))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fullPath}\"")
                {
                    UseShellExecute = true
                });
                return proc is not null;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public bool OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch
        {
            return false;
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            return false;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo(fullPath)
            {
                UseShellExecute = true
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155) // ERROR_NO_ASSOCIATION
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(fullPath)
                {
                    UseShellExecute = true,
                    Verb = "openas"
                });
                return true;
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SyncContext?.MarkClosed();
        if (Hwnd != 0)
        {
            ActiveWindows.TryRemove(Hwnd, out _);
            _ = NativeMethods.DestroyWindow(Hwnd);
            Hwnd = 0;
        }
        if (_backgroundBrush != 0)
        {
            _ = NativeMethods.DeleteObject(_backgroundBrush);
            _backgroundBrush = 0;
        }
    }

    private static unsafe void EnsureClassRegistered(nint hInstance, string className)
    {
        if (!RegisteredClasses.TryAdd(className, 0))
            return;

        fixed (char* pClassName = className)
        {
            var wc = new NativeMethods.WNDCLASSEXW
            {
                CbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
                Style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
                LpfnWndProc = &WndProc,
                HInstance = hInstance,
                HCursor = NativeMethods.LoadCursorW(0, NativeMethods.IDC_ARROW),
                LpszClassName = pClassName
            };

            if (NativeMethods.RegisterClassExW(&wc) == 0)
            {
                RegisteredClasses.TryRemove(className, out _);
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to register Win32 window class.");
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            if (!ActiveWindows.TryGetValue(hwnd, out var window))
            {
                if (_creatingWindow is not null)
                {
                    window = _creatingWindow;
                    ActiveWindows[hwnd] = window;
                }
            }

            if (window is not null)
                return window.HandleMessage(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Meloberry.Gui] Unhandled exception in WndProc (msg=0x{msg:X4}): {ex}");
            if (msg == NativeMethods.WM_DESTROY)
            {
                NativeMethods.PostQuitMessage(0);
                return 0;
            }
        }

        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    internal static unsafe bool TryFocusExistingAndHandoffWorkspace(string? workspacePath, string? windowClassName = null)
    {
        var effectiveClassName = string.IsNullOrWhiteSpace(windowClassName) ? WindowClassName : windowClassName.Trim();
        var existingHwnd = NativeMethods.FindWindowW(effectiveClassName, null);
        if (existingHwnd == 0)
            return false;

        if (NativeMethods.IsIconic(existingHwnd))
        {
            _ = NativeMethods.ShowWindow(existingHwnd, NativeMethods.SW_RESTORE);
        }
        _ = NativeMethods.SetForegroundWindow(existingHwnd);

        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            try
            {
                var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspacePath.Trim()));
                fixed (char* pStr = normalized)
                {
                    var cds = new NativeMethods.COPYDATASTRUCT
                    {
                        DwData = WorkspaceHandoffCopyDataToken,
                        CbData = (normalized.Length + 1) * sizeof(char),
                        LpData = (nint)pStr
                    };
                    _ = NativeMethods.SendMessageW(existingHwnd, NativeMethods.WM_COPYDATA, 0, (nint)(&cds));
                }
            }
            catch
            {
                // Ignore malformed handoff path.
            }
        }

        return true;
    }

    internal static bool TryDecodeWorkspaceHandoffPayload(ReadOnlySpan<byte> payload, out string workspacePath)
    {
        workspacePath = string.Empty;
        if (payload.IsEmpty || payload.Length > MaxWorkspaceHandoffBytes || (payload.Length & 1) != 0)
            return false;

        var decoded = Encoding.Unicode.GetString(payload).TrimEnd('\0');
        if (string.IsNullOrWhiteSpace(decoded) || decoded.Contains('\0'))
            return false;

        workspacePath = decoded;
        return true;
    }

    internal static bool ShouldEmitResize(nuint sizeType, int width, int height) =>
        sizeType != NativeMethods.SIZE_MINIMIZED && width > 0 && height > 0;

    private unsafe nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_APP_INVOKE:
                SyncContext?.DrainPending();
                return 0;

            case NativeMethods.WM_COPYDATA:
            {
                if (lParam != 0)
                {
                    var cds = *(NativeMethods.COPYDATASTRUCT*)lParam;
                    if (cds.DwData == WorkspaceHandoffCopyDataToken &&
                        cds.LpData != 0 &&
                        cds.CbData >= sizeof(char) &&
                        cds.CbData <= MaxWorkspaceHandoffBytes)
                    {
                        var span = new ReadOnlySpan<byte>((void*)cds.LpData, cds.CbData);
                        if (TryDecodeWorkspaceHandoffPayload(span, out var raw))
                        {
                            SyncContext?.Post(_ => WorkspaceHandoffRequested?.Invoke(raw), null);
                        }
                        return 1;
                    }
                }
                return 0;
            }

            case NativeMethods.WM_ERASEBKGND:
                if (_backgroundBrush != 0 && NativeMethods.GetClientRect(hwnd, out var eraseRect))
                {
                    _ = NativeMethods.FillRect((nint)wParam, in eraseRect, _backgroundBrush);
                    return 1;
                }
                break;

            case NativeMethods.WM_PAINT:
            {
                nint hdc = NativeMethods.BeginPaint(hwnd, out var ps);
                try
                {
                    if (hdc != 0 && _backgroundBrush != 0)
                        _ = NativeMethods.FillRect(hdc, in ps.RcPaint, _backgroundBrush);
                }
                finally
                {
                    _ = NativeMethods.EndPaint(hwnd, in ps);
                }
                return 0;
            }

            case NativeMethods.WM_SIZE:
            {
                int width = (int)(lParam & 0xFFFF);
                int height = (int)((lParam >> 16) & 0xFFFF);
                try
                {
                    if (ShouldEmitResize(wParam, width, height))
                        Resized?.Invoke(width, height);
                    bool isMaximized = NativeMethods.IsZoomed(hwnd);
                    if (isMaximized != _lastMaximized)
                    {
                        _lastMaximized = isMaximized;
                        MaximizedStateChanged?.Invoke(isMaximized);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Meloberry.Gui] Exception in Resized handler: {ex}");
                }
                return 0;
            }

            case NativeMethods.WM_DPICHANGED:
            {
                if (lParam != 0)
                {
                    var suggested = *(NativeMethods.RECT*)lParam;
                    _ = NativeMethods.SetWindowPos(
                        hwnd,
                        0,
                        suggested.Left,
                        suggested.Top,
                        suggested.Right - suggested.Left,
                        suggested.Bottom - suggested.Top,
                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                }
                return 0;
            }

            case NativeMethods.WM_GETMINMAXINFO:
            {
                if (lParam != 0)
                {
                    uint dpi = NativeMethods.GetDpiForWindow(hwnd);
                    if (dpi == 0) dpi = 96;
                    var mmi = (NativeMethods.MINMAXINFO*)lParam;
                    mmi->PtMinTrackSize.X = (int)Math.Round(640.0 * dpi / 96.0);
                    mmi->PtMinTrackSize.Y = (int)Math.Round(480.0 * dpi / 96.0);
                    return 0;
                }
                break;
            }

            case NativeMethods.WM_NCCALCSIZE:
                if (_borderlessChrome && wParam != 0)
                {
                    if (NativeMethods.IsZoomed(hwnd) && lParam != 0)
                    {
                        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                        var mi = new NativeMethods.MONITORINFO { CbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                        if (monitor != 0 && NativeMethods.GetMonitorInfoW(monitor, ref mi))
                        {
                            var ncp = (NativeMethods.NCCALCSIZE_PARAMS*)lParam;
                            ncp->Rgrc0 = mi.RcWork;
                        }
                    }
                    return 0;
                }
                break;

            case NativeMethods.WM_NCHITTEST:
                if (_borderlessChrome && !NativeMethods.IsZoomed(hwnd) && NativeMethods.GetWindowRect(hwnd, out var wr))
                {
                    int x = (short)(lParam & 0xFFFF);
                    int y = (short)((lParam >> 16) & 0xFFFF);
                    int border = GetResizeBorderThickness();
                    bool left = x >= wr.Left && x < wr.Left + border;
                    bool right = x <= wr.Right && x > wr.Right - border;
                    bool top = y >= wr.Top && y < wr.Top + border;
                    bool bottom = y <= wr.Bottom && y > wr.Bottom - border;

                    if (top && left) return NativeMethods.HTTOPLEFT;
                    if (top && right) return NativeMethods.HTTOPRIGHT;
                    if (bottom && left) return NativeMethods.HTBOTTOMLEFT;
                    if (bottom && right) return NativeMethods.HTBOTTOMRIGHT;
                    if (left) return NativeMethods.HTLEFT;
                    if (right) return NativeMethods.HTRIGHT;
                    if (top) return NativeMethods.HTTOP;
                    if (bottom) return NativeMethods.HTBOTTOM;
                }
                break;

            case NativeMethods.WM_DESTROY:
                ActiveWindows.TryRemove(hwnd, out _);
                Hwnd = 0;
                SyncContext?.MarkClosed();
                try
                {
                    Closed?.Invoke();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Meloberry.Gui] Exception in Closed handler: {ex}");
                }
                finally
                {
                    NativeMethods.PostQuitMessage(0);
                }
                return 0;
        }

        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
