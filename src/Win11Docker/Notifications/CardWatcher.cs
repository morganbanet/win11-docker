using System.Drawing.Imaging;
using Win11Docker.Native;
using Win11Docker.Taskbar;

namespace Win11Docker.Notifications;

/// <summary>
/// Watches the notification cards inside the pop-up window through UI Automation, on a thread of
/// its own, while a pop-up is on screen in a left corner. Windows animates a leaving card by
/// sliding it right inside the window; UI Automation reports that movement, which is the only
/// sign of a card starting to leave. Each card is photographed while it is at rest, so that when
/// it starts to leave, a picture of it can slide out to the left instead.
/// </summary>
internal sealed class CardWatcher : IDisposable
{
    private const string CardClass = "FlexibleToastView";
    private const int PollMs = 12;

    /// <summary>Called on the poll thread: a card at this screen rectangle (where it rested) started to leave.</summary>
    public event Action<RectI, Bitmap>? Leaving;

    /// <summary>Called on the poll thread: a card that was leaving is gone (or was not leaving after all).</summary>
    public event Action? Settled;

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop;
    private nint _window;       // the pop-up window to watch, 0 = none
    private RectI _lastWindow;  // its rectangle at the last poll
    private volatile bool _steady;  // the window is where it belongs (not sliding in), so cards can be photographed

    private IUIAutomation? _uia;
    private IUIAutomationCacheRequest? _request;
    private readonly List<Card> _cards = new();
    private readonly HashSet<string> _errors = new();

    private sealed class Card
    {
        public RectI Rect;          // screen rectangle last seen
        public int RestX = int.MaxValue; // smallest x inside the window while at rest: where it sits
        public int StillPolls;      // polls in a row it has not moved, with the window steady
        public Bitmap? Photo;
        public RectI PhotoRect;
        public long PhotoAt;
        public bool Leaving;
        public long LeftAt;
        public bool Seen;
    }

    public CardWatcher()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "notification cards" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>Starts (or with 0, stops) watching a pop-up window.</summary>
    public void Watch(nint window)
    {
        Interlocked.Exchange(ref _window, window);
        if (window != 0) _wake.Set();
    }

    public bool Steady
    {
        set => _steady = value;
    }

    private void Run()
    {
        while (!_stop)
        {
            nint window = Volatile.Read(ref _window);
            if (window == 0)
            {
                Forget();
                _wake.WaitOne(1000);
                continue;
            }
            try
            {
                Poll(window);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException or ArgumentException)
            {
                // The window went away or is busy: try again next time (noted once, for diagnosis).
                if (_errors.Add(ex.GetType().Name + ex.HResult)) Log.Write($"notification cards: 0x{ex.HResult:X8} {ex.Message}");
            }
            catch (Exception ex)
            {
                // Once each, and slow down: something about this pop-up does not suit the watcher.
                if (_errors.Add(ex.GetType().Name + ex.Message)) Log.Write("notification cards: " + ex);
                Thread.Sleep(500);
            }
            Thread.Sleep(PollMs);
        }
        Forget();
    }

    private void Poll(nint window)
    {
        if (_uia is null || _request is null)
        {
            // All or nothing, so a failure part way through is simply tried again next time.
            var uia = UiaIds.Create();
            var request = uia.CreateCacheRequest();
            request.AddProperty(UiaIds.BoundingRectangle);
            request.AddProperty(UiaIds.ClassName);
            request.put_TreeScope(UiaIds.TreeScopeSubtree);
            request.put_TreeFilter(uia.get_ControlViewCondition());
            request.put_AutomationElementMode(UiaIds.ElementModeFull);
            _uia = uia;
            _request = request;
        }
        if (Win32.WindowRect(window) is not { IsEmpty: false } win) return;

        var found = new List<RectI>();
        if (_uia.ElementFromHandleBuildCache(window, _request) is not { } root) return;
        Collect(root, found, 0);

        long now = Environment.TickCount64;
        int dpi = Math.Max(96, (int)Win32.GetDpiForWindow(window));
        int threshold = 24 * dpi / 96;
        // The window is where it belongs and did not move since the last poll. While it slides in,
        // UI Automation reports the cards a poll or so behind it, which would put their resting
        // place further left than it really is.
        bool windowStill = _steady && win == _lastWindow;
        _lastWindow = win;

        foreach (var c in _cards) c.Seen = false;
        foreach (var rect in found)
        {
            // The same card as before: the one nearest to it vertically.
            var card = _cards.Where(c => !c.Seen && Math.Abs(c.Rect.Top - rect.Top) < rect.Height / 2)
                             .OrderBy(c => Math.Abs(c.Rect.Top - rect.Top)).FirstOrDefault();
            if (card is null) _cards.Add(card = new Card { Rect = rect });
            card.Seen = true;

            int x = rect.Left - win.Left;
            int lastX = card.Rect.Left - win.Left;
            bool still = rect == card.Rect && windowStill;
            card.StillPolls = still ? card.StillPolls + 1 : 0;
            card.Rect = rect;
            if (card.Leaving) continue;
            // Only settled positions count as at rest: a few polls without any movement.
            bool atRest = card.StillPolls >= 3;
            if (atRest) card.RestX = Math.Min(card.RestX, x);

            // Moving right, well past where it rests (pressing a card shrinks it a little, which
            // moves its left edge right too, but not this far): it is leaving.
            if (card.Photo is not null && x > card.RestX + threshold && x > lastX + 1)
            {
                card.Leaving = true;
                card.LeftAt = now;
                Leaving?.Invoke(card.PhotoRect, card.Photo);
                card.Photo = null; // handed over
                continue;
            }

            // At rest and steady: keep a fresh photo of it.
            if (atRest && x == card.RestX && now - card.PhotoAt > 400)
                TakePhoto(card, rect, dpi);
        }

        // Cards that were leaving and are gone now, or that stayed after all (a drag let go).
        bool settled = false;
        foreach (var c in _cards.Where(c => c.Leaving && (!c.Seen || now - c.LeftAt > 1500)).ToList())
        {
            settled = true;
            c.Photo?.Dispose();
            _cards.Remove(c);
        }
        foreach (var c in _cards.Where(c => !c.Seen && !c.Leaving).ToList())
        {
            c.Photo?.Dispose();
            _cards.Remove(c);
        }
        if (settled) Settled?.Invoke();
    }

    private static void Collect(IUIAutomationElement element, List<RectI> found, int depth)
    {
        if (depth > 6) return;
        if (element.GetCachedPropertyValue(UiaIds.ClassName) as string == CardClass)
        {
            if (element.GetCachedPropertyValue(UiaIds.BoundingRectangle) is double[] { Length: 4 } r && r[2] > 0 && r[3] > 0)
                found.Add(new RectI((int)Math.Round(r[0]), (int)Math.Round(r[1]),
                                    (int)Math.Round(r[0] + r[2]), (int)Math.Round(r[1] + r[3])));
            return;
        }
        var children = element.GetCachedChildren();
        if (children is null) return;
        for (int i = 0; i < children.get_Length(); i++) Collect(children.GetElement(i), found, depth + 1);
    }

    private static void TakePhoto(Card card, RectI rect, int dpi)
    {
        var shot = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(shot))
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, shot.Size);
        card.Photo?.Dispose();
        card.Photo = shot;
        card.PhotoRect = rect;
        card.PhotoAt = Environment.TickCount64;
    }

    private void Forget()
    {
        foreach (var c in _cards) c.Photo?.Dispose();
        _cards.Clear();
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(1000);
    }
}
