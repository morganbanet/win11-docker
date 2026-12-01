using Win11Docker.Native;
using Win11Docker.Settings;

namespace Win11Docker.Taskbar;

/// <summary>Everything the engine tracks for one taskbar window. Used only on the engine thread.</summary>
internal sealed class TaskbarSession : IDisposable
{
    private readonly TaskbarLayoutReader _reader = new();
    private readonly TaskbarShaper _shaper;
    private readonly TransitionPolicy _transition = new();
    private readonly AutoHideController _autoHide = new();

    private TaskbarLayout? _layout;
    private RectI _lastWindow;
    private RectI _lastTrayWindow;
    private uint _lastDpi;
    private int _lastVersion = -1;
    private (int Left, int Width)? _lastProbe;
    private long _nextFull;
    private long _nextProbe;
    private int _misses;
    private bool _autoHideOn;
    private bool _maximised;
    private long _nextMaximisedCheck;
    private bool _reportedUnmeasurable;
    private bool _appsFollowProbe; // the icon strip's rectangle is exactly the apps segment
    private long _lastStripChange;
    private List<Pill>? _lastFinal;        // what was applied on the previous tick
    private SwapOverlay? _overlay;         // slide animation in flight, if any
    private List<Pill>? _overlayTarget;    // the shape that animation ends in

    public TaskbarSession(TaskbarWindow taskbar)
    {
        Taskbar = taskbar;
        _shaper = new TaskbarShaper(taskbar.Hwnd);
    }

    public TaskbarWindow Taskbar { get; private set; }

    /// <summary>
    /// Takes a fresh description of the same taskbar window. Right after explorer starts, the
    /// taskbar window exists before its XAML content does, so the child windows found at attach
    /// time can be incomplete; the engine re-describes every taskbar on each re-scan.
    /// </summary>
    public void UpdateWindow(TaskbarWindow taskbar)
    {
        if (taskbar.TrayNotify == Taskbar.TrayNotify && taskbar.InputSites.SequenceEqual(Taskbar.InputSites))
            return;
        Log.Write($"0x{taskbar.Hwnd:X} child windows changed (input sites={taskbar.InputSites.Count})");
        Taskbar = taskbar;
        _reader.Invalidate();
        _nextFull = 0;
        _reportedUnmeasurable = false;
    }

    /// <summary>The taskbar window is gone (explorer restarted); the engine drops this session.</summary>
    public bool Lost { get; private set; }

    /// <summary>
    /// One pass. <paramref name="layoutHint"/> means something happened that may have changed
    /// the icons (window opened/closed, display change). Returns true to ask for fast ticking.
    /// </summary>
    public bool Tick(long now, AppSettings settings, int settingsVersion, bool layoutHint, bool burst)
    {
        nint hwnd = Taskbar.Hwnd;
        if (!Win32.IsWindow(hwnd) || Win32.WindowRect(hwnd) is not { } window)
        {
            Lost = true;
            return false;
        }

        if (!settings.Enabled)
        {
            DropOverlay();
            if (_shaper.IsApplied) _shaper.Restore();
            _transition.Reset();
            _autoHide.Reset();
            _lastVersion = settingsVersion;
            return false;
        }

        uint dpi = Win32.GetDpiForWindow(hwnd);
        bool moved = window != _lastWindow;
        bool resized = window.Width != _lastWindow.Width || window.Height != _lastWindow.Height || dpi != _lastDpi;
        bool settingsChanged = settingsVersion != _lastVersion;
        bool wantFast = moved;

        // The legacy tray window still tracks the XAML tray's extent, so it is a free change detector.
        RectI trayWindow = Taskbar.TrayNotify != 0 ? Win32.WindowRect(Taskbar.TrayNotify) ?? default : default;
        bool trayChanged = trayWindow.Width != _lastTrayWindow.Width
                           || trayWindow.Left - window.Left != _lastTrayWindow.Left - _lastWindow.Left;

        bool needFull = layoutHint || resized || trayChanged || now >= _nextFull;

        if (!needFull && (burst || now >= _nextProbe))
        {
            // Cheap check: did the icon strip move or change size (relative to the window)?
            var probe = _reader.Probe();
            _nextProbe = now + 90;
            if (probe is { } p && _lastProbe is { } q)
            {
                var rel = (Left: p.Left - window.Left, p.Width);
                if (rel.Left != q.Left || rel.Width != q.Width)
                {
                    _lastStripChange = now;
                    if (_appsFollowProbe && _layout is not null)
                    {
                        // The icon strip is the apps segment, so follow it frame by frame during
                        // the taskbar's own animation without a full (expensive) re-read each time.
                        _layout = new TaskbarLayout(_layout.Segments
                            .Select(s => s.Kind == SegmentKind.Apps
                                ? new Segment(SegmentKind.Apps, rel.Left, rel.Left + rel.Width)
                                : s)
                            .ToList());
                        _lastProbe = rel;
                        wantFast = true;
                        _nextFull = Math.Min(_nextFull, now + 250); // confirm once things settle
                    }
                    else
                    {
                        needFull = true;
                    }
                }
            }
            else if (probe is null != _lastProbe is null)
            {
                needFull = true;
            }
        }

        if (needFull)
        {
            var layout = _reader.Read(Taskbar, window);
            // Use the strip position from the same snapshot as the layout (a separate probe now
            // could already be a later animation frame).
            (int Left, int Width)? strip = _reader.CanProbe && _reader.StripAtLastRead is { } p
                ? (p.Left - window.Left, p.Width)
                : null;
            if (strip != _lastProbe) _lastStripChange = now;
            _lastProbe = strip;
            // Without the cheap probe, fall back to reading more often.
            // Safety net only: icon changes are caught by the probe and tray changes by the tray
            // window's size, so a full read is rarely the first to notice anything.
            _nextFull = now + (_reader.CanProbe ? 3000 : 400);
            _nextProbe = now + 90;

            if (layout is not null)
            {
                _misses = 0;
                if (!layout.SameAs(_layout))
                {
                    Log.Write($"0x{hwnd:X} layout: {layout}");
                    wantFast = true;
                }
                _layout = layout;
                _reportedUnmeasurable = false;
                // In a settled taskbar the icon strip's rectangle is exactly the apps segment, and
                // then the cheap probe alone can drive the apps pill. Mid-animation the two can
                // differ by a few pixels, so only a mismatch on a settled taskbar turns this off.
                var apps = layout.Segments.Where(s => s.Kind == SegmentKind.Apps).ToList();
                bool matches = apps.Count == 1 && _lastProbe is { } lp
                               && apps[0].Left == lp.Left && apps[0].Width == lp.Width;
                if (matches) _appsFollowProbe = true;
                else if (apps.Count != 1 || _lastProbe is null || now - _lastStripChange > 600) _appsFollowProbe = false;
            }
            else if (++_misses >= 6 && !_autoHide.IsHidden)
            {
                // Keep the last good layout through short hiccups, then give up and un-clip.
                _layout = null;
            }

            _autoHideOn = Win32.IsTaskbarAutoHide();
        }

        // "Fill while maximised": nothing announces a window being maximised or restored, so
        // look for one several times a second (a quick pass over the open windows).
        if (!settings.FillOnMaximise)
        {
            if (_maximised) _transition.Reset();
            _maximised = false;
        }
        else if (layoutHint || settingsChanged || now >= _nextMaximisedCheck)
        {
            _nextMaximisedCheck = now + 100;
            bool maximised = Win32.AnyMaximisedWindowOn(Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST));
            if (maximised != _maximised)
            {
                _maximised = maximised;
                _transition.Reset(); // switch at once, both ways
                wantFast = true;
            }
        }

        _lastWindow = window;
        _lastTrayWindow = trayWindow;
        _lastDpi = dpi;

        if (_layout is null)
        {
            if (!_reportedUnmeasurable)
            {
                Log.Write($"0x{hwnd:X} cannot be measured; leaving it untouched");
                _reportedUnmeasurable = true;
            }
            if (_shaper.IsApplied) _shaper.Restore();
            _transition.Reset();
            _lastVersion = settingsVersion;
            return false;
        }

        double scale = dpi / 96.0;
        List<Pill> pills = _maximised
            ? RegionBuilder.FullBar(window.Width, window.Height)
            : RegionBuilder.Build(window.Width, window.Height, _layout.Segments, settings.Shape, scale);

        if (pills.Count == 0)
        {
            if (_shaper.IsApplied) _shaper.Restore();
            _lastVersion = settingsVersion;
            return false;
        }

        if (settingsChanged) _transition.Reset(); // settings apply instantly, no hold
        _lastVersion = settingsVersion;

        var smoothed = _transition.Update(pills, now);
        wantFast |= _transition.Pending;

        Win32.GetCursorPos(out var cursor);
        var input = new AutoHideInput(_autoHideOn, settings.SeparateReveal, window,
                                      Win32.MonitorRect(hwnd), cursor.X, cursor.Y, scale);
        var final = _autoHide.Update(input, smoothed);
        wantFast |= _autoHideOn && !_autoHide.IsHidden;

        var swap = _autoHide.TakeSwap();

        // An overlay animation in flight is only valid for the exact shape it was started for.
        if (_overlay is not null
            && (_overlay.IsDone || swap is not null || _autoHide.IsHidden
                || _overlayTarget is null || !final.SequenceEqual(_overlayTarget)))
        {
            _overlay.Cancel();
            _overlay = null;
            _overlayTarget = null;
        }

        if (swap is { } s && _lastFinal is not null && _shaper.IsOurs())
        {
            // One pill replaces another while the taskbar is up: slide them (see SwapOverlay).
            // The overlays go up first, then the region changes underneath them, then they move.
            var outgoing = _lastFinal.Where(p => p.Kind == s.From).ToList();
            var incoming = final.Where(p => p.Kind == s.To).ToList();
            if (outgoing.Count > 0 && incoming.Count > 0)
            {
                _overlay = SwapOverlay.Begin(hwnd, window, _autoHide.DockedTop, outgoing, incoming);
                _overlayTarget = _overlay is null ? null : final.ToList();
            }
        }

        _shaper.Apply(final, now);
        _overlay?.Go();
        _lastFinal = final.ToList();
        return wantFast;
    }

    /// <summary>True while Windows' auto-hide is on for this taskbar (the engine then ticks a bit faster).</summary>
    public bool AutoHideOn => _autoHideOn;

    public void Restore()
    {
        DropOverlay();
        _shaper.Restore();
        _transition.Reset();
        _autoHide.Reset();
    }

    public void Dispose()
    {
        DropOverlay();
        _shaper.Dispose();
    }

    private void DropOverlay()
    {
        _overlay?.Cancel();
        _overlay = null;
        _overlayTarget = null;
        _lastFinal = null;
    }
}
