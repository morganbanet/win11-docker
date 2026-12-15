using System.Runtime.InteropServices;
using System.Text;
using Win11Docker.Taskbar;

namespace Win11Docker.Native;

internal static class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public RectI ToRectI() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public nint hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public nint lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    public const int RGN_OR = 2;
    public const int RGN_DIFF = 4;
    public const int RGN_COPY = 5;

    public const uint ABM_GETSTATE = 4;
    public const int ABS_AUTOHIDE = 1;

    public const int WM_SETTINGCHANGE = 0x001A;
    public const int WM_DISPLAYCHANGE = 0x007E;

    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint EVENT_OBJECT_CLOAKED = 0x8017;
    public const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    public const uint WINEVENT_OUTOFCONTEXT = 0;
    public const uint WINEVENT_SKIPOWNPROCESS = 2;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;
    public const int OBJID_WINDOW = 0;

    public const int HSHELL_WINDOWCREATED = 1;
    public const int HSHELL_WINDOWDESTROYED = 2;
    public const int HSHELL_WINDOWACTIVATED = 4;
    public const int HSHELL_RUDEAPPACTIVATED = 0x8004;

    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int DWMWA_CLOAKED = 14;

    public delegate void WinEventDelegate(nint hook, uint ev, nint hwnd, int idObject, int idChild,
                                          uint thread, uint time);

    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    // ---- user32 ----

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindowEx(nint parent, nint childAfter, string? className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(nint hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint hwnd);

    /// <summary>On success the system owns <paramref name="rgn"/>; on failure (0) the caller still does.</summary>
    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(nint hwnd, nint rgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    /// <summary>Copies the window region into an existing region. 0 = error / no region.</summary>
    [DllImport("user32.dll")]
    public static extern int GetWindowRgn(nint hwnd, nint rgn);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterShellHookWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeregisterShellHookWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(nint icon);

    /// <summary>Lets another process bring its window to the front. -1 = any process.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint hwnd);

    // ---- gdi32 ----

    [DllImport("gdi32.dll")]
    public static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    /// <summary>Right/bottom are exclusive and one pixel short; the last two values are diameters.</summary>
    [DllImport("gdi32.dll")]
    public static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom,
                                                 int ellipseWidth, int ellipseHeight);

    /// <summary><paramref name="dest"/> must already exist.</summary>
    [DllImport("gdi32.dll")]
    public static extern int CombineRgn(nint dest, nint src1, nint src2, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EqualRgn(nint a, nint b);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll")]
    public static extern int GetRgnBox(nint rgn, out RECT box);

    // ---- shell32 / dwmapi ----

    [DllImport("shell32.dll")]
    public static extern nint SHAppBarMessage(uint msg, ref APPBARDATA data);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("kernel32.dll")]
    public static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    public static extern bool TerminateProcess(nint process, uint exitCode);

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;

    // ---- overlays (layered windows and DWM thumbnails) ----

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int Cx, Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    public const uint DWM_TNP_RECTDESTINATION = 0x1;
    public const uint DWM_TNP_RECTSOURCE = 0x2;
    public const uint DWM_TNP_OPACITY = 0x4;
    public const uint DWM_TNP_VISIBLE = 0x8;
    public const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    public const int WS_EX_TOPMOST = 0x8;
    public const int WS_EX_TRANSPARENT = 0x20;
    public const int WS_EX_TOOLWINDOW = 0x80;
    public const int WS_EX_LAYERED = 0x80000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const uint ULW_ALPHA = 2;
    public const int SW_HIDE = 0;

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(nint thumbnail);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);

    /// <summary>Blocks until the compositor has presented the next frame.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref POINT dst, ref SIZE size,
        nint hdcSrc, ref POINT src, uint colorKey, ref BLENDFUNCTION blend, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("gdi32.dll")]
    public static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    public static extern nint SelectObject(nint hdc, nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    // ---- appearance: foreground window, window messages to the Explorer component ----

    public static readonly nint HWND_MESSAGE = -3;
    public const int WM_COPYDATA = 0x004A;
    public const uint SMTO_ABORTIFHUNG = 0x2;
    public const int GW_OWNER = 4;
    public const int GWL_EXSTYLE = -20;

    [StructLayout(LayoutKind.Sequential)]
    public struct COPYDATASTRUCT
    {
        public nint dwData;
        public int cbData;
        public nint lpData;
    }

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    public static extern nint GetWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(nint hwnd, int msg, nint wParam, nint lParam);

    public const int WM_APP = 0x8000;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    public static extern nint SendMessageTimeout(nint hwnd, int msg, nint wParam, ref COPYDATASTRUCT lParam,
                                                 uint flags, uint timeoutMs, out nint result);

    public static string WindowText(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---- helpers ----

    public static string ClassName(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static RectI? WindowRect(nint hwnd) =>
        GetWindowRect(hwnd, out var r) ? r.ToRectI() : null;

    public static RectI MonitorRect(nint hwnd)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        return GetMonitorInfo(monitor, ref info) ? info.rcMonitor.ToRectI() : default;
    }

    [DllImport("user32.dll")]
    public static extern nint MonitorFromRect(ref RECT rect, uint flags);

    /// <summary>True when any part of the rectangle is on a monitor.</summary>
    public static bool IsOnAnyMonitor(RectI r)
    {
        var rect = new RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
        return MonitorFromRect(ref rect, 0 /* MONITOR_DEFAULTTONULL */) != 0;
    }

    /// <summary>The work area (screen minus docked taskbars) of the monitor the window is on.</summary>
    public static RectI WorkArea(nint hwnd)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        return GetMonitorInfo(monitor, ref info) ? info.rcWork.ToRectI() : default;
    }

    /// <summary>True when Windows' "Automatically hide the taskbar" setting is on.</summary>
    public static bool IsTaskbarAutoHide()
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return ((long)SHAppBarMessage(ABM_GETSTATE, ref data) & ABS_AUTOHIDE) != 0;
    }

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PtInRegion(nint rgn, int x, int y);

    /// <summary>
    /// The x ranges of a window's region along one row (window coordinates), e.g. "1233..2208 3195..3437".
    /// Diagnostic only.
    /// </summary>
    public static string RegionRow(nint hwnd, int y, int width)
    {
        nint rgn = CreateRectRgn(0, 0, 0, 0);
        try
        {
            if (GetWindowRgn(hwnd, rgn) == 0) return "none";
            var sb = new StringBuilder();
            int start = -1;
            for (int x = 0; x <= width; x++)
            {
                bool inside = x < width && PtInRegion(rgn, x, y);
                if (inside && start < 0) start = x;
                if (!inside && start >= 0)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(start).Append("..").Append(x);
                    start = -1;
                }
            }
            return sb.Length == 0 ? "empty" : sb.ToString();
        }
        finally
        {
            DeleteObject(rgn);
        }
    }

    /// <summary>Type (0 none/error, 1 null, 2 simple, 3 complex) and bounding box of a window's region.</summary>
    public static (int Type, RectI Box) RegionInfo(nint hwnd)
    {
        nint rgn = CreateRectRgn(0, 0, 0, 0);
        try
        {
            int type = GetWindowRgn(hwnd, rgn);
            GetRgnBox(rgn, out var box);
            return (type, box.ToRectI());
        }
        finally
        {
            DeleteObject(rgn);
        }
    }

    /// <summary>True when a visible, maximised, non-cloaked window sits on the given monitor.</summary>
    public static bool AnyMaximisedWindowOn(nint monitor)
    {
        bool found = false;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != monitor) return true;
            var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (!GetWindowPlacement(hwnd, ref placement) || placement.showCmd != SW_SHOWMAXIMIZED) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            found = true;
            return false;
        }, 0);
        return found;
    }
}
