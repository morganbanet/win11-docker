using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>
/// Applies a set of pills to one taskbar window as its window region, notices when explorer
/// puts its own region back, and restores the taskbar.
/// </summary>
internal sealed class TaskbarShaper : IDisposable
{
    private readonly nint _hwnd;
    private readonly bool _explorerHadFullRegion;
    private nint _appliedCopy;          // private copy of what we last applied, for EqualRgn
    private List<Pill>? _appliedPills;

    // Fight guard: explorer re-asserting its region repeatedly.
    private long _fightWindowStart;
    private int _fightCount;
    private long _backoffUntil;

    public TaskbarShaper(nint hwnd)
    {
        _hwnd = hwnd;
        // Explorer normally keeps a plain full-size region on the taskbar. Remember only that
        // fact (not the region itself, which would go stale after a resolution or DPI change).
        var (type, box) = Win32.RegionInfo(hwnd);
        var window = Win32.WindowRect(hwnd);
        _explorerHadFullRegion = type == 2 && window is { } w
                                 && box == new RectI(0, 0, w.Width, w.Height);
    }

    public bool IsApplied => _appliedPills is not null;

    /// <summary>How many times explorer replaced our region since the last apply of new pills.</summary>
    public int Reasserts { get; private set; }

    /// <summary>True when the window's current region is still the one we applied.</summary>
    public bool IsOurs()
    {
        if (_appliedCopy == 0) return false;
        nint current = Win32.CreateRectRgn(0, 0, 0, 0);
        try
        {
            return Win32.GetWindowRgn(_hwnd, current) != 0 && Win32.EqualRgn(current, _appliedCopy);
        }
        finally
        {
            Win32.DeleteObject(current);
        }
    }

    /// <summary>
    /// Makes the taskbar consist of exactly these pills. Does nothing when they are already in
    /// place. Returns true when the region is (now) ours.
    /// </summary>
    public bool Apply(IReadOnlyList<Pill> pills, long nowMs)
    {
        bool same = _appliedPills is not null && _appliedPills.SequenceEqual(pills);
        if (same)
        {
            if (IsOurs()) return true;

            // Explorer put its own region back.
            if (nowMs < _backoffUntil) return false;
            Reasserts++;
            if (nowMs - _fightWindowStart > 2000)
            {
                _fightWindowStart = nowMs;
                _fightCount = 0;
            }
            if (++_fightCount > 5)
            {
                _backoffUntil = nowMs + 5000;
                Log.Write("explorer keeps resetting the taskbar region; backing off for 5 s");
                return false;
            }
        }
        else
        {
            Reasserts = 0;
        }

        nint region = BuildRegion(pills);
        nint copy = Win32.CreateRectRgn(0, 0, 0, 0);
        Win32.CombineRgn(copy, region, 0, Win32.RGN_COPY);

        if (Win32.SetWindowRgn(_hwnd, region, true) == 0)
        {
            // Failed: we still own both regions.
            Win32.DeleteObject(region);
            Win32.DeleteObject(copy);
            return false;
        }

        // Success: the system owns `region` now; never touch it again.
        if (_appliedCopy != 0) Win32.DeleteObject(_appliedCopy);
        _appliedCopy = copy;
        _appliedPills = pills.ToList();
        return true;
    }

    /// <summary>Puts the taskbar back the way explorer had it.</summary>
    public void Restore()
    {
        if (Win32.IsWindow(_hwnd))
        {
            nint region = 0;
            if (_explorerHadFullRegion && Win32.WindowRect(_hwnd) is { } w)
                region = Win32.CreateRectRgn(0, 0, w.Width, w.Height);
            if (Win32.SetWindowRgn(_hwnd, region, true) == 0 && region != 0)
                Win32.DeleteObject(region);
        }
        Forget();
    }

    public void Dispose() => Forget();

    private void Forget()
    {
        if (_appliedCopy != 0) Win32.DeleteObject(_appliedCopy);
        _appliedCopy = 0;
        _appliedPills = null;
    }

    private static nint BuildRegion(IReadOnlyList<Pill> pills)
    {
        nint region = Win32.CreateRectRgn(0, 0, 0, 0);
        foreach (var pill in pills)
        {
            var r = pill.Rect;
            if (r.IsEmpty) continue;
            // CreateRoundRectRgn excludes the right/bottom edge and comes out one pixel short, so
            // pass +1; its last two parameters are ellipse diameters, not radii.
            nint part = pill.Radius > 0
                ? Win32.CreateRoundRectRgn(r.Left, r.Top, r.Right + 1, r.Bottom + 1, pill.Radius * 2, pill.Radius * 2)
                : Win32.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            if (part == 0) continue;
            Win32.CombineRgn(region, region, part, Win32.RGN_OR);
            Win32.DeleteObject(part);
        }
        return region;
    }

    /// <summary>
    /// Removes any custom region from every taskbar. Used by --restore and the watchdog, which
    /// have no record of what explorer had; no region at all is always safe.
    /// </summary>
    public static void ResetAll()
    {
        foreach (var taskbar in TaskbarLocator.FindAll())
            Win32.SetWindowRgn(taskbar.Hwnd, 0, true);
    }
}
