using System.Diagnostics;
using Win11Docker.Native;
using Win11Docker.Taskbar;

namespace Win11Docker.Notifications;

/// <summary>
/// Watches Windows' notification pop-ups ("toasts"): moves them to the chosen corner and plays
/// Win11 Docker's chime when one appears. Windows keeps a single pop-up window, uncloaks it for
/// each notification, grows it from nothing to its size, and cloaks it again afterwards. It
/// places it in the bottom-right corner each time; this moves it, keeping the gap Windows left.
///
/// Windows slides notifications in from the right, and out to the right, inside that window. In a
/// left corner (or at the top centre) that would look like they came out of, and went into, thin
/// air. So there, with the left edge (or the top edge) of the screen:
/// - arriving, the window waits hidden just off that edge until Windows' slide is over, then
///   slides in from the edge itself;
/// - leaving (spotted through UI Automation by <see cref="CardWatcher"/>), the real card is cut out
///   of the window and a picture of it slides out past the edge instead.
///
/// Runs on the UI thread (the WinEvent callbacks and the animation timer arrive there).
/// </summary>
internal sealed class NotificationMover : IDisposable
{
    private const string ToastClass = "Windows.UI.Core.CoreWindow";

    /// <summary>How long Windows' own slide inside the window takes; this one starts when it is done.</summary>
    private const int WindowsSlideMs = 230;
    private const int SlideInMs = 280;
    private const int SlideOutMs = 220;
    private const int UncoverDelayMs = 150;

    /// <summary>The pop-up window's title, which is the only thing telling it apart from other shell windows.</summary>
    private static readonly HashSet<string> ToastTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "New notification", "Neue Benachrichtigung", "Nouvelle notification", "Nueva notificación",
        "Nuova notifica", "Nieuwe melding", "Nova notificação", "Nowe powiadomienie", "Ny meddelelse",
        "Ny avisering", "Ny varsling", "Uusi ilmoitus", "Новое уведомление", "新通知", "新しい通知", "새 알림",
    };

    private static readonly HashSet<string> HostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellExperienceHost", "ShellHost",
    };

    private readonly Win32.WinEventDelegate _callback; // kept alive while hooked
    private readonly Dictionary<uint, string> _processNames = new();
    private readonly HashSet<string> _reported = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10 };
    private readonly Stopwatch _clock = new();
    private readonly List<(OutgoingCard Card, Stopwatch Clock)> _outgoing = new();
    private SynchronizationContext? _ui;
    private CardWatcher? _cards;
    private nint _showHook, _cloakHooks, _moveHook;
    private uint _movePid;
    private bool _active, _chime;
    private bool _squareCorners;       // the cards have square corners (see ToastCorners)
    private NotificationCorner _corner = NotificationCorner.BottomRight;

    private nint _toast;
    private bool _onScreen;            // uncloaked and not yet cloaked again
    private bool _arriving;            // uncloaked, not yet given a size
    private int _height;               // last non-empty height, to notice another notification joining
    private (int X, int Y)? _gap;      // Windows' own gap from the corner, measured
    private (int X, int Y)? _placed;   // where this last put the window
    private int _slideFrom;            // x (or y) the slide starts at, off screen; the slide runs while the clock does

    // The window region: all of it hidden, or leaving cards cut out of it (window-relative), or none.
    private bool _concealed;
    private readonly List<RectI> _cutOut = new();
    private int _uncoverCount;         // the first this many cut-outs go at _uncoverAt (their cards are gone)
    private long _uncoverAt;
    private bool _hasRegion;

    public NotificationMover()
    {
        _callback = OnWinEvent;
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>A notification popped up (on the UI thread).</summary>
    public event Action? PopupShown;

    private bool Moving => _corner != NotificationCorner.BottomRight;
    private SlideEdge Edge => Moving ? NotificationPlacement.SlideEdgeFor(_corner) : SlideEdge.None;
    private bool Slides => Edge != SlideEdge.None;

    public void Update(bool enabled, NotificationCorner corner, bool chime, bool squareCorners)
    {
        _ui ??= SynchronizationContext.Current;
        _squareCorners = enabled && squareCorners;
        bool active = enabled && (corner != NotificationCorner.BottomRight || chime || squareCorners);
        _chime = enabled && chime;
        var previous = _corner;
        _corner = enabled ? corner : NotificationCorner.BottomRight;
        if (active == _active && _corner == previous) return;

        if (active && !_active)
        {
            // The pop-up window is created once and then kept: Windows uncloaks it for each
            // notification (and cloaks it again afterwards) rather than showing and hiding it.
            const uint flags = Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS;
            _showHook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_SHOW, 0, _callback, 0, 0, flags);
            _cloakHooks = Win32.SetWinEventHook(Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_UNCLOAKED, 0, _callback, 0, 0, flags);
        }
        else if (!active && _active)
        {
            Unhook();
        }
        _active = active;
        Log.Write($"notifications: corner {_corner}, chime {(_chime ? "on" : "off")}");

        // A pop-up on screen right now goes to the new corner straight away.
        StopSlide();
        if (_active) AdoptLiveToast();
        if (IsLive(_toast))
        {
            Place(_toast, _corner);
            SetConcealed(_toast, false);
        }
        WatchCards();
    }

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!_active || hwnd == 0 || idObject != Win32.OBJID_WINDOW || idChild != 0) return;
        try
        {
            switch (ev)
            {
                case Win32.EVENT_OBJECT_SHOW or Win32.EVENT_OBJECT_UNCLOAKED:
                    if (!IsToast(hwnd, out uint pid)) return;
                    if (hwnd != _toast)
                    {
                        _toast = hwnd;
                        _placed = null;
                    }
                    if (pid != _movePid) HookMoves(pid);
                    if (ev == Win32.EVENT_OBJECT_UNCLOAKED || !_onScreen) Arrived(hwnd);
                    break;

                case Win32.EVENT_OBJECT_CLOAKED when hwnd == _toast:
                    _onScreen = _arriving = false;
                    _height = 0;
                    StopSlide();
                    _cutOut.Clear();
                    _uncoverCount = 0;
                    _concealed = false;
                    ApplyRegion(hwnd); // nothing hidden or cut out while it waits for the next one
                    WatchCards();
                    break;

                case Win32.EVENT_OBJECT_LOCATIONCHANGE when hwnd == _toast:
                    Changed(hwnd);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("notifications: " + ex.Message);
        }
    }

    /// <summary>
    /// A pop-up already on screen when this starts (an alarm or reminder waits there until
    /// answered). Windows does not uncloak it again for notifications joining it, so it would
    /// otherwise never be noticed.
    /// </summary>
    private void AdoptLiveToast()
    {
        if (IsLive(_toast)) return;
        nint found = 0;
        foreach (nint hwnd in ToastWindows())
            if (IsLive(hwnd) && IsToast(hwnd, out _))
            {
                found = hwnd;
                break;
            }
        if (found == 0 || Win32.WindowRect(found) is not { IsEmpty: false } rect) return;

        _toast = found;
        _placed = null;
        Win32.GetWindowThreadProcessId(found, out uint pid);
        if (pid != _movePid) HookMoves(pid);
        _onScreen = true;
        _arriving = false;
        _height = rect.Height;
        MeasureGap(rect, Win32.WorkArea(found), (int)Win32.GetDpiForWindow(found));
        Log.Write($"notifications: a pop-up was already on screen at {rect}");
    }

    /// <summary>A notification popped up.</summary>
    private void Arrived(nint hwnd)
    {
        _onScreen = true;
        _arriving = true;
        _height = 0;
        StopSlide();
        _cutOut.Clear();
        _uncoverCount = 0;
        if (_chime) NotificationSound.Play();
        PopupShown?.Invoke();
        // Windows puts it in its own corner first; keep it invisible until it is where it belongs,
        // so it does not flash there for a frame.
        if (Moving) SetConcealed(hwnd, true);
        WatchCards();
        Changed(hwnd);
    }

    /// <summary>The pop-up window was moved or resized (by Windows, or by this).</summary>
    private void Changed(nint hwnd)
    {
        if (!_onScreen || Win32.WindowRect(hwnd) is not { IsEmpty: false } rect) return;

        // Another notification joined the ones on screen.
        if (_height > 0 && rect.Height > _height + 8 && _chime) NotificationSound.Play();
        _height = rect.Height;

        if (_arriving)
        {
            // The first real size after uncloaking is Windows' own placement: its corner and gap.
            _arriving = false;
            MeasureGap(rect, Win32.WorkArea(hwnd), (int)Win32.GetDpiForWindow(hwnd));
            if (Slides && StartSlide(hwnd, rect)) return;
        }
        if (_clock.IsRunning)
        {
            Slide(); // Windows put it back in its corner mid-slide: correct it now, not a frame later
            return;
        }
        if (Moving) Place(hwnd, _corner);
        SetConcealed(hwnd, false);
        Steady(true);
    }

    // ------------------------------------------------------------------ sliding in

    /// <summary>Parks the window just off the screen edge; the timer slides it in once Windows' own slide is done.</summary>
    private bool StartSlide(nint hwnd, RectI rect)
    {
        var monitor = Win32.MonitorRect(hwnd);
        var target = Target(hwnd, rect, _corner);
        RectI parked;
        if (Edge == SlideEdge.Top)
        {
            _slideFrom = monitor.Top - rect.Height;
            parked = new RectI(target.X, _slideFrom, target.X + rect.Width, monitor.Top);
        }
        else
        {
            _slideFrom = monitor.Left - rect.Width;
            parked = new RectI(_slideFrom, target.Y, monitor.Left, target.Y + rect.Height);
        }
        // Off the edge must really be off screen, not on a monitor further left (or above).
        if (Win32.IsOnAnyMonitor(parked)) return false;

        Move(hwnd, parked.Left, parked.Top);
        Steady(false);
        _clock.Restart();
        _timer.Start();
        return true;
    }

    /// <summary>Where the window is at this point of the slide in.</summary>
    private (int X, int Y) SlidePoint((int X, int Y) target, double progress) =>
        Edge == SlideEdge.Top
            ? (target.X, NotificationPlacement.SlidePosition(_slideFrom, target.Y, progress))
            : (NotificationPlacement.SlidePosition(_slideFrom, target.X, progress), target.Y);

    private void Tick()
    {
        if (_clock.IsRunning) Slide();
        SlideOut();
        Uncover();
        if (!_clock.IsRunning && _outgoing.Count == 0 && _uncoverCount == 0) _timer.Stop();
    }

    private void Slide()
    {
        nint hwnd = _toast;
        if (!IsLive(hwnd) || Win32.WindowRect(hwnd) is not { IsEmpty: false } rect)
        {
            StopSlide();
            SetConcealed(hwnd, false);
            return;
        }
        var target = Target(hwnd, rect, _corner);
        long elapsed = _clock.ElapsedMilliseconds - WindowsSlideMs;
        if (elapsed < 0)
        {
            var parked = SlidePoint(target, 0);
            if ((rect.Left, rect.Top) != parked) Move(hwnd, parked.X, parked.Y);
            return;
        }
        double progress = elapsed / (double)SlideInMs;
        var at = SlidePoint(target, progress);
        Move(hwnd, at.X, at.Y);
        SetConcealed(hwnd, false); // off screen and on its way in: it can be seen now
        if (progress >= 1)
        {
            StopSlide();
            Steady(true);
        }
    }

    private void StopSlide() => _clock.Reset();

    // ------------------------------------------------------------------ sliding out

    private void WatchCards()
    {
        bool watch = _active && _onScreen && Slides && IsLive(_toast);
        if (watch && _cards is null)
        {
            _cards = new CardWatcher();
            _cards.Leaving += (rect, photo) => Post(() => CardLeaving(rect, photo), photo);
            _cards.Settled += () => Post(CardsSettled, null);
        }
        _cards?.Watch(watch ? _toast : 0);
    }

    private void Steady(bool steady)
    {
        if (_cards is not null) _cards.Steady = steady;
    }

    private void Post(Action action, IDisposable? orDispose)
    {
        if (_ui is null)
        {
            orDispose?.Dispose();
            return;
        }
        _ui.Post(_ => action(), null);
    }

    /// <summary>A card started to leave: cut it out of the window and slide its picture out through the edge.</summary>
    private void CardLeaving(RectI card, Bitmap photo)
    {
        using (photo)
        {
            nint hwnd = _toast;
            var edge = Edge;
            if (!_onScreen || edge == SlideEdge.None || Win32.WindowRect(hwnd) is not { IsEmpty: false } win) return;

            int dpi = Math.Max(96, (int)Win32.GetDpiForWindow(hwnd));
            int margin = 12 * dpi / 96; // its shadow too
            // From its left edge to the window's right edge, where Windows is sliding it to.
            _cutOut.Add(new RectI(card.Left - win.Left - margin, card.Top - win.Top - margin,
                                  win.Width, card.Bottom - win.Top + margin));
            ApplyRegion(hwnd);

            Log.Write($"notifications: a card is leaving from {card}; sliding it out through the {edge.ToString().ToLowerInvariant()} edge");
            var monitor = Win32.MonitorRect(hwnd);
            var outgoing = new OutgoingCard(card, photo, edge, edge == SlideEdge.Top ? monitor.Top : monitor.Left,
                                            _squareCorners ? 0 : 8 * dpi / 96);
            _outgoing.Add((outgoing, Stopwatch.StartNew()));
            _timer.Start();
        }
    }

    private void SlideOut()
    {
        for (int i = _outgoing.Count - 1; i >= 0; i--)
        {
            var (card, clock) = _outgoing[i];
            double t = clock.ElapsedMilliseconds / (double)SlideOutMs;
            card.SetProgress(t * t); // speeding up as it goes, like Windows' own exit
            if (t >= 1)
            {
                card.Dispose();
                _outgoing.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// The cards that left are gone: soon nothing needs cutting out any more. UI Automation stops
    /// reporting a leaving card a frame or two before Windows stops drawing it, so the cut-out
    /// stays a moment longer; otherwise the real card flashes up mid-way through its own exit.
    /// </summary>
    private void CardsSettled()
    {
        if (_cutOut.Count == 0) return;
        _uncoverCount = _cutOut.Count;
        _uncoverAt = Environment.TickCount64 + UncoverDelayMs;
        _timer.Start();
    }

    private void Uncover()
    {
        if (_uncoverCount == 0 || Environment.TickCount64 < _uncoverAt) return;
        _cutOut.RemoveRange(0, Math.Min(_uncoverCount, _cutOut.Count));
        _uncoverCount = 0;
        ApplyRegion(_toast);
    }

    // ------------------------------------------------------------------ the window region

    /// <summary>An empty window region hides the pop-up without Windows noticing; none shows it again.</summary>
    private void SetConcealed(nint hwnd, bool hide)
    {
        if (_concealed == hide) return;
        _concealed = hide;
        ApplyRegion(hwnd);
    }

    private void ApplyRegion(nint hwnd)
    {
        if (hwnd == 0 || !Win32.IsWindow(hwnd)) return;
        nint region = 0;
        if (_concealed)
        {
            region = Win32.CreateRectRgn(0, 0, 0, 0);
        }
        else if (_cutOut.Count > 0 && Win32.WindowRect(hwnd) is { IsEmpty: false } win)
        {
            region = Win32.CreateRectRgn(0, 0, win.Width, win.Height);
            foreach (var r in _cutOut)
            {
                nint hole = Win32.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
                Win32.CombineRgn(region, region, hole, Win32.RGN_DIFF);
                Win32.DeleteObject(hole);
            }
        }

        if (region != 0)
        {
            if (Win32.SetWindowRgn(hwnd, region, true) == 0) Win32.DeleteObject(region);
            else _hasRegion = true;
        }
        else if (_hasRegion)
        {
            Win32.SetWindowRgn(hwnd, 0, true);
            _hasRegion = false;
        }
    }

    /// <summary>Makes sure no pop-up window is left hidden or cut (for --restore and the watchdog).</summary>
    public static void RevealAll()
    {
        foreach (nint hwnd in ToastWindows())
            if (ToastTitles.Contains(Win32.WindowText(hwnd)))
                Win32.SetWindowRgn(hwnd, 0, true);
    }

    /// <summary>
    /// Every top-level window of the pop-up's class. (EnumWindows would leave them out: it skips
    /// the windows of packaged apps, and the notification host is one.)
    /// </summary>
    private static List<nint> ToastWindows()
    {
        var list = new List<nint>();
        nint w = 0;
        while ((w = Win32.FindWindowEx(0, w, ToastClass, null)) != 0 && list.Count < 500) list.Add(w);
        return list;
    }

    // ------------------------------------------------------------------ placing

    /// <summary>Moves the pop-up into the corner, unless it is already there.</summary>
    private void Place(nint hwnd, NotificationCorner corner)
    {
        if (Win32.WindowRect(hwnd) is not { IsEmpty: false } rect) return;
        var target = Target(hwnd, rect, corner);
        if (target != (rect.Left, rect.Top)) Move(hwnd, target.X, target.Y);
    }

    private (int X, int Y) Target(nint hwnd, RectI rect, NotificationCorner corner)
    {
        var work = Win32.WorkArea(hwnd);
        int dpi = (int)Win32.GetDpiForWindow(hwnd);
        return NotificationPlacement.Target(rect, work, _gap ?? NotificationPlacement.DefaultGap(dpi), corner,
                                            NotificationPlacement.TopLift(dpi));
    }

    /// <summary>
    /// Windows' gap from its corner, from a placement of its own. Only measured where Windows has
    /// just put the window in its corner (arrival, or a pop-up found on screen): when another
    /// notification joins, Windows moves the window up before making it taller, and that moment
    /// would look like a much bigger gap.
    /// </summary>
    private void MeasureGap(RectI rect, RectI work, int dpi)
    {
        if (_placed != (rect.Left, rect.Top) && NotificationPlacement.GapFromHome(rect, work, dpi) is { } gap)
            _gap = gap;
    }

    private void Move(nint hwnd, int x, int y)
    {
        _placed = (x, y);
        Win32.SetWindowPos(hwnd, 0, x, y, 0, 0,
            Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_ASYNCWINDOWPOS);
    }

    // ------------------------------------------------------------------ finding the window

    private bool IsToast(nint hwnd, out uint pid)
    {
        pid = 0;
        string cls = Win32.ClassName(hwnd);
        if (cls != ToastClass) return false;
        Win32.GetWindowThreadProcessId(hwnd, out pid);
        if (!HostProcesses.Contains(ProcessName(pid))) return false;

        string title = Win32.WindowText(hwnd);
        bool toast = ToastTitles.Contains(title);
        // Other shell windows of this kind, once each, to help when Windows renames things.
        if (!toast && _reported.Count < 20 && _reported.Add(title))
            Log.Write($"notifications: not a pop-up: \"{title}\" {Win32.WindowRect(hwnd)}");
        return toast;
    }

    private string ProcessName(uint pid)
    {
        if (_processNames.TryGetValue(pid, out string? name)) return name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch (ArgumentException)
        {
            name = "";
        }
        if (_processNames.Count > 200) _processNames.Clear();
        _processNames[pid] = name;
        return name;
    }

    /// <summary>Size and position changes, only from the process that shows the pop-ups.</summary>
    private void HookMoves(uint pid)
    {
        if (_moveHook != 0) Win32.UnhookWinEvent(_moveHook);
        _moveHook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE, 0,
                                          _callback, pid, 0, Win32.WINEVENT_OUTOFCONTEXT);
        _movePid = pid;
    }

    /// <summary>On screen now: not destroyed, hidden or cloaked.</summary>
    private static bool IsLive(nint hwnd) =>
        hwnd != 0 && Win32.IsWindow(hwnd) && Win32.IsWindowVisible(hwnd) &&
        Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked == 0;

    private void Unhook()
    {
        if (_showHook != 0) Win32.UnhookWinEvent(_showHook);
        if (_cloakHooks != 0) Win32.UnhookWinEvent(_cloakHooks);
        if (_moveHook != 0) Win32.UnhookWinEvent(_moveHook);
        _showHook = _cloakHooks = _moveHook = 0;
        _movePid = 0;
    }

    public void Dispose()
    {
        StopSlide();
        _timer.Dispose();
        Unhook();
        _active = false;
        _cards?.Dispose();
        foreach (var (card, _) in _outgoing) card.Dispose();
        _outgoing.Clear();
        _cutOut.Clear();
        _uncoverCount = 0;
        _concealed = false;
        ApplyRegion(_toast);
        if (IsLive(_toast)) Place(_toast, NotificationCorner.BottomRight);
    }
}
