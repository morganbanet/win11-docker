using Win11Docker.Native;
using Win11Docker.Settings;

namespace Win11Docker.Taskbar;

/// <summary>Everything the engine tracks for one taskbar window. Used only on the engine thread.</summary>
internal sealed class TaskbarSession : IDisposable
{
    private readonly TaskbarLayoutReader _reader = new();
    private readonly TaskbarShaper _shaper;
    private readonly PillAnimator _animator = new();
    private static readonly bool DebugTargets = File.Exists(Path.Combine(AppContext.BaseDirectory, "debug-targets"));
    private List<Pill>? _lastTarget;

    // Alignment switch in progress: the span the pill covers (old places to new places).
    private (int Left, int Right)? _flightHull;
    private (int Left, int Right)? _lastFlightReading;
    private long _flightStart, _flightLastChange;

    // "Hide the tray pill until hovered".
    private readonly TrayPeek _trayPeek = new();
    private bool _trayShown = true;

    /// <summary>The pointer is over the tray pill's place on the taskbar (or the screen edge below it).</summary>
    private static bool TrayHovered(List<Pill> tray, RectI window, Win32.POINT cursor, double scale)
    {
        int pad = (int)Math.Round(8 * scale);
        int y = cursor.Y;
        if (y < window.Top || y >= window.Bottom) return false;
        int x = cursor.X - window.Left;
        return tray.Any(p => x >= p.Rect.Left - pad && x < p.Rect.Right + pad);
    }

    /// <summary>Something belonging to the tray is open: a tray icon's menu, the hidden-icons panel,
    /// or the calendar / notifications / quick settings.</summary>
    private static bool TrayPartOpen()
    {
        nint menu = Win32.FindWindowEx(0, 0, "#32768", null);
        if (menu != 0 && Win32.IsWindowVisible(menu)) return true;
        nint fg = Win32.GetForegroundWindow();
        if (fg == 0) return false;
        string cls = Win32.ClassName(fg);
        if (cls is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow" or "Xaml_WindowedPopupClass")
            return true;
        if (cls == "Windows.UI.Core.CoreWindow")
        {
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                return p.ProcessName is "ShellExperienceHost" or "ShellHost";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
        return false;
    }
    private const int FlightSettleMs = 180; // readings unchanged this long = the icons have landed
    private const int FlightMinMs = 400;

    /// <summary>
    /// The icon alignment setting has just changed, so the icons are about to fly to the other
    /// side. Start covering where they are going right away, before the first of them moves.
    /// </summary>
    public void ExpectAlignment(bool centred, long now)
    {
        if (AppsSegment(_layout) is not { } before || _lastWindow.Width <= 0) return;
        int width = before.Right - before.Left;
        int left = centred ? (_lastWindow.Width - width) / 2 : 0;
        if (_flightHull is null) StartFlight(before, now);
        WidenFlight((left, left + width), now);
    }

    private static (int Left, int Right)? AppsSegment(TaskbarLayout? layout)
    {
        if (layout is null) return null;
        foreach (var s in layout.Segments)
            if (s.Kind == SegmentKind.Apps) return (s.Left, s.Right);
        return null;
    }

    private void StartFlight((int Left, int Right) before, long now)
    {
        _flightHull = before;
        _lastFlightReading = before;
        _flightStart = _flightLastChange = now;
        Log.Write($"0x{Taskbar.Hwnd:X} icons moving: covering from {before.Left}..{before.Right}");
    }

    private void WidenFlight((int Left, int Right) reading, long now)
    {
        if (_flightHull is not { } hull) return;
        if (_lastFlightReading != reading) _flightLastChange = now;
        _lastFlightReading = reading;
        _flightHull = (Math.Min(hull.Left, reading.Left), Math.Max(hull.Right, reading.Right));
    }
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
            _animator.Reset();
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

        // While the taskbar flies its icons around (alignment switch), keep reading so the end of
        // the flight is noticed promptly.
        bool needFull = layoutHint || resized || trayChanged || _flightHull is not null || now >= _nextFull;
        bool flightEnded = false;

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
                    bool bigJump = Math.Abs(rel.Left - q.Left) > 100
                                   || Math.Abs(rel.Left + rel.Width - (q.Left + q.Width)) > 100;
                    if (bigJump)
                    {
                        // The strip's outline jumps straight to where the icons are going when
                        // the alignment is switched: the icons are about to fly there.
                        if (_flightHull is null && AppsSegment(_layout) is { } before) StartFlight(before, now);
                        WidenFlight((rel.Left, rel.Left + rel.Width), now);
                        _lastProbe = rel;
                        _appsFollowProbe = false;
                        needFull = true;
                        wantFast = true;
                    }
                    else if (_appsFollowProbe && _layout is not null)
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

                // Alignment switch: the icons fly one by one from their old places to their new
                // ones, and what the taskbar reports meanwhile does not match the screen. Cover
                // everything from the old places to the new ones until the readings settle.
                var before = AppsSegment(_layout);
                var after = AppsSegment(layout);
                if (_flightHull is null && before is { } b && after is { } a
                    && (layout.IconsInFlight || Math.Abs(a.Left - b.Left) > 100 || Math.Abs(a.Right - b.Right) > 100))
                {
                    StartFlight(b, now);
                }
                if (_flightHull is not null && after is { } seen) WidenFlight(seen, now);

                _layout = layout;
                _reportedUnmeasurable = false;
                // In a settled taskbar the icon strip's rectangle is exactly the apps segment, and
                // then the cheap probe alone can drive the apps pill. Mid-animation the two can
                // differ by a few pixels, so only a mismatch on a settled taskbar turns this off.
                var apps = layout.Segments.Where(s => s.Kind == SegmentKind.Apps).ToList();
                bool matches = apps.Count == 1 && _lastProbe is { } lp
                               && apps[0].Left == lp.Left && apps[0].Width == lp.Width;
                if (_flightHull is not null) _appsFollowProbe = false;
                else if (matches) _appsFollowProbe = true;
                else if (apps.Count != 1 || _lastProbe is null || now - _lastStripChange > 600) _appsFollowProbe = false;
            }
            else if (++_misses >= 6 && !_autoHide.IsHidden)
            {
                // Keep the last good layout through short hiccups, then give up and un-clip.
                _layout = null;
            }

            _autoHideOn = Win32.IsTaskbarAutoHide();
        }

        if (_flightHull is not null)
        {
            wantFast = true;
            // Landed: nothing has changed for a moment.
            if (now - _flightLastChange > FlightSettleMs && now - _flightStart > FlightMinMs)
            {
                _flightHull = null;
                _lastFlightReading = null;
                flightEnded = true;
            }
        }

        // "Fill while maximised": nothing announces a window being maximised or restored, so
        // look for one several times a second (a quick pass over the open windows).
        bool wasMaximised = _maximised;
        if (!settings.FillOnMaximise)
        {
            _maximised = false;
        }
        else if (layoutHint || settingsChanged || now >= _nextMaximisedCheck)
        {
            _nextMaximisedCheck = now + 50;
            bool maximised = Win32.AnyMaximisedWindowOn(Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST));
            if (maximised != _maximised)
            {
                _maximised = maximised;
                wantFast = true; // the pills spread out into the full bar (or back) smoothly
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
            _animator.Reset();
            _lastVersion = settingsVersion;
            return false;
        }

        double scale = dpi / 96.0;
        IReadOnlyList<Segment> segments = _layout.Segments;
        if (_flightHull is { } hull)
        {
            segments = segments.Select(s => s.Kind == SegmentKind.Apps
                ? new Segment(SegmentKind.Apps, hull.Left, hull.Right)
                : s).ToList();
        }
        List<Pill> pills = RegionBuilder.Build(window.Width, window.Height, segments, settings.Shape, scale);
        if (_maximised)
        {
            // Every pill spreads out to the whole bar, so the change can be animated pill by pill.
            var full = new RectI(0, 0, window.Width, window.Height);
            pills = pills.Select(p => p with { Rect = full, Radius = 0 }).ToList();
        }

        if (pills.Count == 0)
        {
            if (_shaper.IsApplied) _shaper.Restore();
            _animator.Reset();
            _lastVersion = settingsVersion;
            return false;
        }

        // Dragging a slider in Settings should follow the slider, not lag behind it.
        // A changed window size or DPI also makes old positions meaningless.
        if (settingsChanged || resized) _animator.Reset();
        _lastVersion = settingsVersion;

        if (DebugTargets && (_lastTarget is null || !_lastTarget.SequenceEqual(pills)))
        {
            Log.Write($"target @{now}: " + string.Join(" ", pills.Select(p => $"{p.Kind}{p.Rect}")));
            _lastTarget = pills.ToList();
        }
        // Maximise, restore and a landed alignment switch are known-final changes: animate them
        // at once, both ways, instead of waiting for the taskbar to settle.
        bool settled = _maximised != wasMaximised || flightEnded;
        var smoothed = _animator.Update(pills, now, settled, urgent: _flightHull is not null);
        wantFast |= _animator.IsAnimating;

        Win32.GetCursorPos(out var cursor);
        var input = new AutoHideInput(_autoHideOn, settings.SeparateReveal, window,
                                      Win32.MonitorRect(hwnd), cursor.X, cursor.Y, scale);
        var final = _autoHide.Update(input, smoothed);
        wantFast |= _autoHideOn && !_autoHide.IsHidden;

        var swap = _autoHide.TakeSwap();

        // "Hide the tray pill until hovered" (with auto-hide on, each pill already reveals on its own).
        (List<Pill> Out, List<Pill> In)? peekSlide = null;
        // Not while the pills are spread into a full bar (maximised window), or while the tray pill
        // overlaps the apps pill: then "the tray pill" is the whole bar, and hiding it would make a
        // second full-width bar slide over the first.
        bool trayStandsAlone = !_maximised
            && final.Where(p => p.Kind == SegmentKind.Tray)
                    .All(t => !final.Any(o => o.Kind != SegmentKind.Tray && o.Rect.Left < t.Rect.Right && t.Rect.Left < o.Rect.Right));
        if (settings.HideTrayUntilHover && !_autoHideOn && trayStandsAlone && final.Any(p => p.Kind == SegmentKind.Tray))
        {
            var tray = final.Where(p => p.Kind == SegmentKind.Tray).ToList();
            bool shown = _trayPeek.Update(TrayHovered(tray, window, cursor, scale), TrayPartOpen(), now);
            if (!shown) final = final.Where(p => p.Kind != SegmentKind.Tray).ToList();
            if (shown != _trayShown)
            {
                peekSlide = shown ? (new List<Pill>(), tray) : (_lastFinal?.Where(p => p.Kind == SegmentKind.Tray).ToList() ?? new(), new List<Pill>());
                _trayShown = shown;
            }
            // Watch the pointer closely while the pill is up or the pointer is near the taskbar,
            // so it appears the moment the pointer arrives.
            wantFast |= shown || (cursor.Y >= window.Top - 40 && cursor.Y < window.Bottom + 2);
        }
        else
        {
            _trayPeek.Reset();
            _trayShown = true;
        }

        // An overlay animation in flight is only valid for the exact shape it was started for.
        if (_overlay is not null
            && (_overlay.IsDone || swap is not null || peekSlide is not null || _autoHide.IsHidden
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

        if (peekSlide is { } slide && _lastFinal is not null && _shaper.IsOurs()
            && (slide.Out.Count > 0 || slide.In.Count > 0))
        {
            // The tray pill slides up into view, or down out of it.
            _overlay = SwapOverlay.Begin(hwnd, window, _autoHide.DockedTop, slide.Out, slide.In);
            _overlayTarget = _overlay is null ? null : final.ToList();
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
        _animator.Reset();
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
