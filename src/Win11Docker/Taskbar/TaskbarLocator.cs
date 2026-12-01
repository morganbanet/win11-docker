using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>One taskbar window and the child windows the reader needs.</summary>
internal sealed record TaskbarWindow(nint Hwnd, bool IsPrimary, IReadOnlyList<nint> InputSites, nint TrayNotify);

internal static class TaskbarLocator
{
    private const string PrimaryClass = "Shell_TrayWnd";
    private const string SecondaryClass = "Shell_SecondaryTrayWnd";
    private const string BridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
    private const string InputSiteClass = "Windows.UI.Input.InputSite.WindowClass";

    public static bool IsTaskbarClass(string className) =>
        className == PrimaryClass || className == SecondaryClass;

    public static nint FindPrimary() => Win32.FindWindowEx(0, 0, PrimaryClass, null);

    /// <summary>The primary taskbar (if any) followed by every secondary-monitor taskbar.</summary>
    public static List<TaskbarWindow> FindAll()
    {
        var list = new List<TaskbarWindow>();

        nint primary = FindPrimary();
        if (primary != 0) list.Add(Describe(primary, true));

        nint secondary = 0;
        while ((secondary = Win32.FindWindowEx(0, secondary, SecondaryClass, null)) != 0)
            list.Add(Describe(secondary, false));

        return list;
    }

    private static TaskbarWindow Describe(nint hwnd, bool primary)
    {
        // The XAML taskbar lives in an input site inside a content bridge. Secondary taskbars
        // have been seen with more than one bridge, so collect them all.
        var sites = new List<nint>();
        nint bridge = 0;
        while ((bridge = Win32.FindWindowEx(hwnd, bridge, BridgeClass, null)) != 0)
        {
            nint site = Win32.FindWindowEx(bridge, 0, InputSiteClass, null);
            if (site != 0) sites.Add(site);
        }

        nint tray = Win32.FindWindowEx(hwnd, 0, "TrayNotifyWnd", null);
        return new TaskbarWindow(hwnd, primary, sites, tray);
    }
}
