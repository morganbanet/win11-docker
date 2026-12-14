using System.Diagnostics;
using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>Works out the <see cref="ScreenFacts"/> for the primary taskbar's monitor.</summary>
internal sealed class ScreenWatcher
{
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dictionary<uint, string> _processNames = new();

    private static readonly HashSet<string> NotAppWindows = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
    };

    public ScreenFacts Read()
    {
        bool start = false, search = false, taskView = false;
        nint foreground = Win32.GetForegroundWindow();
        if (foreground != 0)
        {
            string cls = Win32.ClassName(foreground);
            if (cls == "Windows.UI.Core.CoreWindow")
            {
                string process = ProcessName(foreground);
                start = process.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);
                search = process.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
                         || process.Equals("SearchApp", StringComparison.OrdinalIgnoreCase);
            }
            else if (cls == "XamlExplorerHostIslandWindow")
            {
                // Task View (and the Alt+Tab switcher, which uses the same kind of window).
                taskView = true;
            }
        }

        nint taskbar = TaskbarLocator.FindPrimary();
        nint monitor = taskbar != 0 ? Win32.MonitorFromWindow(taskbar, Win32.MONITOR_DEFAULTTONEAREST) : 0;
        bool visible = false, maximised = false;
        if (monitor != 0)
        {
            Win32.EnumWindows((hwnd, _) =>
            {
                if (!IsAppWindow(hwnd, monitor)) return true;
                visible = true;
                var placement = new Win32.WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<Win32.WINDOWPLACEMENT>() };
                if (Win32.GetWindowPlacement(hwnd, ref placement) && placement.showCmd == Win32.SW_SHOWMAXIMIZED)
                {
                    maximised = true;
                    return false; // nothing more to learn
                }
                return true;
            }, 0);
        }

        return new ScreenFacts(visible, maximised, start, search, taskView);
    }

    private bool IsAppWindow(nint hwnd, nint monitor)
    {
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != 0) return false;
        if (((long)Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) & Win32.WS_EX_TOOLWINDOW) != 0) return false;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST) != monitor) return false;
        if (NotAppWindows.Contains(Win32.ClassName(hwnd))) return false;
        if (Win32.WindowText(hwnd).Length == 0) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return false;
        return Win32.WindowRect(hwnd) is { IsEmpty: false };
    }

    private string ProcessName(nint hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (_processNames.TryGetValue(pid, out var name)) return name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            name = "";
        }
        if (_processNames.Count > 200) _processNames.Clear();
        _processNames[pid] = name;
        return name;
    }
}
