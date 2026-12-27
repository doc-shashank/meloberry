using System.Runtime.InteropServices;

namespace Meloberry.Gui.Windowing;

internal static unsafe partial class NativeMethods
{
    internal const uint WM_DESTROY = 0x0002;
    internal const uint WM_SIZE = 0x0005;
    internal const uint WM_PAINT = 0x000F;
    internal const uint WM_CLOSE = 0x0010;
    internal const uint WM_ERASEBKGND = 0x0014;
    internal const uint WM_GETMINMAXINFO = 0x0024;
    internal const uint WM_NCCALCSIZE = 0x0083;
    internal const uint WM_NCHITTEST = 0x0084;
    internal const uint WM_NCLBUTTONDOWN = 0x00A1;
    internal const uint WM_COPYDATA = 0x004A;
    internal const uint WM_DPICHANGED = 0x02E0;
    internal const uint WM_APP_INVOKE = 0x8001;

    internal const nuint SIZE_MINIMIZED = 1;

    internal const int HTCAPTION = 2;
    internal const int HTLEFT = 10;
    internal const int HTRIGHT = 11;
    internal const int HTTOP = 12;
    internal const int HTTOPLEFT = 13;
    internal const int HTTOPRIGHT = 14;
    internal const int HTBOTTOM = 15;
    internal const int HTBOTTOMLEFT = 16;
    internal const int HTBOTTOMRIGHT = 17;

    internal const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    internal const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    internal const uint WS_EX_APPWINDOW = 0x00040000;

    internal const uint CS_HREDRAW = 0x0002;
    internal const uint CS_VREDRAW = 0x0001;

    internal const int CW_USEDEFAULT = unchecked((int)0x80000000);

    internal const int SW_SHOW = 5;
    internal const int SW_MINIMIZE = 6;
    internal const int SW_MAXIMIZE = 3;
    internal const int SW_RESTORE = 9;

    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const uint SWP_FRAMECHANGED = 0x0020;

    internal const uint MB_OK = 0x00000000;
    internal const uint MB_ICONERROR = 0x00000010;

    internal const int IDC_ARROW = 32512;

    internal const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    internal const uint DWMWA_SYSTEMBACKDROP_TYPE = 38;
    internal const int DWMSBT_MAINWINDOW = 2; // Mica

    internal const uint OFN_EXPLORER = 0x00080000;
    internal const uint OFN_FILEMUSTEXIST = 0x00001000;
    internal const uint OFN_PATHMUSTEXIST = 0x00000800;
    internal const uint OFN_OVERWRITEPROMPT = 0x00000002;
    internal const uint OFN_NOCHANGEDIR = 0x00000008;

    private static readonly Guid CLSID_FileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid IID_IFileOpenDialog = new("D57C7288-D4AD-4768-BE02-9D969532D960");
    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const uint COINIT_DISABLE_OLE1DDE = 0x4;
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint FOS_NOCHANGEDIR = 0x00000008;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    internal const int VK_LBUTTON = 0x01;
    internal const int MAX_PATH_EXTENDED = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MINMAXINFO
    {
        public POINT PtReserved;
        public POINT PtMaxSize;
        public POINT PtMaxPosition;
        public POINT PtMinTrackSize;
        public POINT PtMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PAINTSTRUCT
    {
        public nint Hdc;
        public int FErase;
        public RECT RcPaint;
        public int FRestore;
        public int FIncUpdate;
        public fixed byte RgbReserved[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NCCALCSIZE_PARAMS
    {
        public RECT Rgrc0;
        public RECT Rgrc1;
        public RECT Rgrc2;
        public nint Lppos;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MONITORINFO
    {
        public uint CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct COPYDATASTRUCT
    {
        public nint DwData;
        public int CbData;
        public nint LpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MARGINS
    {
        public int CxLeftWidth;
        public int CxRightWidth;
        public int CyTopHeight;
        public int CyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public POINT Pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNDCLASSEXW
    {
        public uint CbSize;
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public nint HInstance;
        public nint HIcon;
        public nint HCursor;
        public nint HbrBackground;
        public char* LpszMenuName;
        public char* LpszClassName;
        public nint HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OPENFILENAMEW
    {
        public uint LStructSize;
        public nint HwndOwner;
        public nint HInstance;
        public char* LpstrFilter;
        public char* LpstrCustomFilter;
        public uint NMaxCustFilter;
        public uint NFilterIndex;
        public char* LpstrFile;
        public uint NMaxFile;
        public char* LpstrFileTitle;
        public uint NMaxFileTitle;
        public char* LpstrInitialDir;
        public char* LpstrTitle;
        public uint Flags;
        public ushort NFileOffset;
        public ushort NFileExtension;
        public char* LpstrDefExt;
        public nint LCustData;
        public nint LpfnHook;
        public char* LpTemplateName;
        public nint PvReserved;
        public uint DwReserved;
        public uint FlagsEx;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial ushort RegisterClassExW(WNDCLASSEXW* lpwcx);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll")]
    internal static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UpdateWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool InvalidateRect(nint hWnd, nint lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    internal static partial void PostQuitMessage(int nExitCode);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool TranslateMessage(in MSG lpMsg);

    [LibraryImport("user32.dll")]
    internal static partial nint DispatchMessageW(in MSG lpMsg);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    internal static partial nint SendMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetClientRect(nint hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    internal static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsZoomed(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    internal static partial short GetAsyncKeyState(int vKey);

    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("user32.dll")]
    internal static partial nint BeginPaint(nint hWnd, out PAINTSTRUCT lpPaint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EndPaint(nint hWnd, in PAINTSTRUCT lpPaint);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint FindWindowW(string? lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    internal static partial int FillRect(nint hDC, in RECT lprc, nint hbr);

    [LibraryImport("gdi32.dll")]
    internal static partial nint CreateSolidBrush(uint crColor);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(nint ho);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MessageBoxW(nint hWnd, string lpText, string lpCaption, uint uType);

    internal static void ShowErrorMessageBox(nint ownerHwnd, string title, string message)
    {
        _ = MessageBoxW(ownerHwnd, message, title, MB_OK | MB_ICONERROR);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, void* pvAttribute, uint cbAttribute);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmExtendFrameIntoClientArea(nint hwnd, in MARGINS pMarInset);

    [LibraryImport("comdlg32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetOpenFileNameW(OPENFILENAMEW* lpofn);

    [LibraryImport("comdlg32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetSaveFileNameW(OPENFILENAMEW* lpofn);

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    internal static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    internal static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    [LibraryImport("ole32.dll")]
    internal static partial void CoTaskMemFree(nint pv);

    internal static void TryEnablePerMonitorDpiAwareness()
    {
        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
        _ = SetProcessDpiAwarenessContext(new nint(-4));
    }

    internal static void TryApplyMicaChrome(nint hwnd, bool dark)
    {
        TrySetDarkMode(hwnd, dark);

        int backdrop = DWMSBT_MAINWINDOW;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &backdrop, sizeof(int));
    }

    internal static void TryApplyDarkMicaChrome(nint hwnd) => TryApplyMicaChrome(hwnd, dark: true);

    internal static void TrySetDarkMode(nint hwnd, bool dark)
    {
        int useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &useDark, sizeof(int));
    }

    internal static void TryExtendFrameIntoClientArea(nint hwnd)
    {
        var margins = new MARGINS
        {
            CxLeftWidth = 1,
            CxRightWidth = 1,
            CyTopHeight = 1,
            CyBottomHeight = 1
        };
        _ = DwmExtendFrameIntoClientArea(hwnd, in margins);
    }

    internal static string? ShowOpenFileDialog(nint ownerHwnd, string? title, string? filter, string? initialDirectory)
    {
        var buffer = new char[MAX_PATH_EXTENDED];
        var filterStr = NormalizeDialogFilter(filter);
        fixed (char* pFile = buffer)
        fixed (char* pFilter = filterStr)
        fixed (char* pTitle = title)
        fixed (char* pInitDir = initialDirectory)
        {
            var ofn = new OPENFILENAMEW
            {
                LStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
                HwndOwner = ownerHwnd,
                LpstrFilter = pFilter,
                NFilterIndex = 1,
                LpstrFile = pFile,
                NMaxFile = (uint)buffer.Length,
                LpstrInitialDir = string.IsNullOrWhiteSpace(initialDirectory) ? null : pInitDir,
                LpstrTitle = string.IsNullOrWhiteSpace(title) ? null : pTitle,
                Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
            };

            return GetOpenFileNameW(&ofn) ? new string(pFile) : null;
        }
    }

    internal static string? ShowSaveFileDialog(nint ownerHwnd, string? title, string? filter, string? defaultFileName, string? initialDirectory)
    {
        var buffer = new char[MAX_PATH_EXTENDED];
        if (!string.IsNullOrWhiteSpace(defaultFileName))
        {
            var trimmed = defaultFileName.Trim();
            trimmed.AsSpan(0, Math.Min(trimmed.Length, buffer.Length - 1)).CopyTo(buffer);
        }

        var filterStr = NormalizeDialogFilter(filter);
        var defaultExt = ExtractDefaultExtension(defaultFileName, filter);
        fixed (char* pFile = buffer)
        fixed (char* pFilter = filterStr)
        fixed (char* pTitle = title)
        fixed (char* pInitDir = initialDirectory)
        fixed (char* pDefExt = defaultExt)
        {
            var ofn = new OPENFILENAMEW
            {
                LStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
                HwndOwner = ownerHwnd,
                LpstrFilter = pFilter,
                NFilterIndex = 1,
                LpstrFile = pFile,
                NMaxFile = (uint)buffer.Length,
                LpstrInitialDir = string.IsNullOrWhiteSpace(initialDirectory) ? null : pInitDir,
                LpstrTitle = string.IsNullOrWhiteSpace(title) ? null : pTitle,
                LpstrDefExt = string.IsNullOrWhiteSpace(defaultExt) ? null : pDefExt,
                Flags = OFN_EXPLORER | OFN_PATHMUSTEXIST | OFN_OVERWRITEPROMPT | OFN_NOCHANGEDIR
            };

            return GetSaveFileNameW(&ofn) ? new string(pFile) : null;
        }
    }

    internal static string? ShowFolderBrowserDialog(nint ownerHwnd, string? title)
    {
        int coHr = CoInitializeEx(0, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        bool coInitialized = coHr >= 0;
        nint dialog = 0;
        nint shellItem = 0;
        try
        {
            if (CoCreateInstance(in CLSID_FileOpenDialog, 0, CLSCTX_INPROC_SERVER, in IID_IFileOpenDialog, out dialog) < 0 || dialog == 0)
                return null;

            void** vtbl = *(void***)dialog;
            uint options = 0;
            _ = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)vtbl[10])(dialog, &options);
            options |= FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR;
            if (((delegate* unmanaged[Stdcall]<nint, uint, int>)vtbl[9])(dialog, options) < 0)
                return null;

            if (!string.IsNullOrWhiteSpace(title))
            {
                fixed (char* pTitle = title)
                    _ = ((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[17])(dialog, pTitle);
            }

            if (((delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[3])(dialog, ownerHwnd) < 0)
                return null;

            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[20])(dialog, &shellItem) < 0 || shellItem == 0)
                return null;

            void** itemVtbl = *(void***)shellItem;
            char* pPath = null;
            if (((delegate* unmanaged[Stdcall]<nint, uint, char**, int>)itemVtbl[5])(shellItem, SIGDN_FILESYSPATH, &pPath) < 0 || pPath == null)
                return null;

            try
            {
                return new string(pPath);
            }
            finally
            {
                CoTaskMemFree((nint)pPath);
            }
        }
        finally
        {
            if (shellItem != 0)
            {
                void** itemVtbl = *(void***)shellItem;
                _ = ((delegate* unmanaged[Stdcall]<nint, uint>)itemVtbl[2])(shellItem);
            }
            if (dialog != 0)
            {
                void** vtbl = *(void***)dialog;
                _ = ((delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2])(dialog);
            }
            if (coInitialized)
                CoUninitialize();
        }
    }

    private static string NormalizeDialogFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return "All Files (*.*)\0*.*\0\0";

        // Accept pipe-separated filters like "PDF Files (*.pdf)|*.pdf|All Files (*.*)|*.*"
        var replaced = filter.Replace('|', '\0');
        if (!replaced.EndsWith("\0\0", StringComparison.Ordinal))
            replaced = replaced.TrimEnd('\0') + "\0\0";
        return replaced;
    }

    internal static string? ExtractDefaultExtension(string? defaultFileName, string? filter)
    {
        if (!string.IsNullOrWhiteSpace(defaultFileName))
        {
            var ext = Path.GetExtension(defaultFileName.Trim()).TrimStart('.');
            if (!string.IsNullOrWhiteSpace(ext) && ext.IndexOfAny(['*', '?']) < 0)
                return ext;
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            var parts = filter.Split(['|', '\0'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < parts.Length; i += 2)
            {
                foreach (var pattern in parts[i].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var ext = Path.GetExtension(pattern).TrimStart('.');
                    if (!string.IsNullOrWhiteSpace(ext) && ext.IndexOfAny(['*', '?']) < 0)
                        return ext;
                }
            }
        }

        return null;
    }
}
