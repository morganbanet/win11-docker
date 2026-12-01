using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>
/// Plays a real slide when one pill replaces another while the taskbar is already up. Windows
/// plays no animation then, and a window region can only uncover content in place, so the
/// motion is done with two kinds of short-lived windows of our own:
///
///   - outgoing pill: a picture of it, taken from the screen while it is still there, slides
///     down and off the screen edge (the real pill is removed from the taskbar underneath);
///   - incoming pill: the real pill is added to the taskbar at its final place but hidden
///     under a cover that shows what was on screen there before; on that cover a live DWM
///     thumbnail of the real pill slides up. When it arrives, the cover is removed and the
///     identical real pill is underneath.
///
/// A DWM thumbnail only shows parts of the taskbar that are inside its window region, which
/// is why the real pill has to be in place (under the cover) before it can be shown sliding.
///
/// Runs on its own short-lived thread so the motion is paced by the compositor.
/// </summary>
internal sealed class SwapOverlay
{
    public const int DefaultDurationMs = 250;

    private readonly nint _taskbar;
    private readonly RectI _window;
    private readonly List<Pill> _outgoing;
    private readonly List<Pill> _incoming;
    private readonly int _durationMs;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ManualResetEvent _go = new(false);
    private readonly ManualResetEvent _cancel = new(false);
    private readonly Thread _thread;
    private volatile bool _cancelled;
    private volatile bool _failed;

    private readonly bool _top; // taskbar docked at the top: everything moves the other way

    private SwapOverlay(nint taskbar, RectI window, bool top, List<Pill> outgoing, List<Pill> incoming, int durationMs)
    {
        _taskbar = taskbar;
        _window = window;
        _top = top;
        _outgoing = outgoing;
        _incoming = incoming;
        _durationMs = durationMs;
        _thread = new Thread(Run) { IsBackground = true, Name = "Win11Docker.SwapOverlay" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>True once the windows are gone (finished, cancelled or failed).</summary>
    public bool IsDone { get; private set; }

    /// <summary>
    /// Puts the overlay windows on screen (nothing visibly changes yet) and returns once they
    /// are showing. The caller then changes the taskbar's region and calls <see cref="Go"/>.
    /// Returns null if the overlays could not be set up; the caller then just swaps instantly.
    /// </summary>
    public static SwapOverlay? Begin(nint taskbar, RectI window, bool dockedTop, IReadOnlyList<Pill> outgoing,
                                     IReadOnlyList<Pill> incoming, int durationMs = DefaultDurationMs)
    {
        var overlay = new SwapOverlay(taskbar, window, dockedTop, outgoing.ToList(), incoming.ToList(), durationMs);
        overlay._thread.Start();
        if (!overlay._ready.Wait(400) || overlay._failed)
        {
            overlay.Cancel();
            return null;
        }
        return overlay;
    }

    /// <summary>The taskbar region has been changed; start moving. Safe to call repeatedly.</summary>
    public void Go() => _go.Set();

    /// <summary>Removes the overlay windows right away and waits until they are gone.</summary>
    public void Cancel()
    {
        _cancelled = true;
        _cancel.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(500);
    }

    private void Run()
    {
        var outgoing = new List<OutgoingPicture>();
        var incoming = new List<IncomingCover>();
        try
        {
            foreach (var pill in _outgoing) outgoing.Add(new OutgoingPicture(pill, _window, _top));
            foreach (var pill in _incoming) incoming.Add(new IncomingCover(pill, _window, _top));
            Application.DoEvents();
            Win32.DwmFlush();
            Win32.DwmFlush(); // make sure the compositor has shown them before anything changes
            _ready.Set();

            if (WaitHandle.WaitAny(new WaitHandle[] { _go, _cancel }, 1000) != 0) return;

            foreach (var cover in incoming) cover.Attach(_taskbar);

            var clock = Stopwatch.StartNew();
            while (!_cancelled)
            {
                double t = Math.Min(1.0, clock.ElapsedMilliseconds / (double)Math.Max(1, _durationMs));
                double rise = 1 - (1 - t) * (1 - t); // quick start, soft landing
                double fall = t * t;                 // gentle start, then away
                foreach (var cover in incoming) cover.SetProgress(rise);
                foreach (var picture in outgoing) picture.SetProgress(fall);
                Application.DoEvents();
                Win32.DwmFlush();
                if (t >= 1.0) break;
            }
            Win32.DwmFlush(); // the arrived thumbnail is on screen before the cover goes
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Write("swap overlay failed: " + ex.Message);
        }
        finally
        {
            foreach (var cover in incoming) cover.Dispose();
            foreach (var picture in outgoing) picture.Dispose();
            IsDone = true;
            _ready.Set();
        }
    }

    /// <summary>A borderless, never-activated, always-on-top window.</summary>
    private sealed class OverlayForm : Form
    {
        private readonly bool _layered;

        public OverlayForm(bool layered, Rectangle bounds)
        {
            _layered = layered;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(1, 1);
            Bounds = bounds;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
                if (_layered) cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
                return cp;
            }
        }
    }

    /// <summary>A picture of a pill that is leaving, sliding out past the screen edge.</summary>
    private sealed class OutgoingPicture : IDisposable
    {
        private readonly OverlayForm _form;
        private readonly int _x, _y, _width, _height, _travel, _edge;
        private readonly bool _top;
        private nint _memoryDc, _bitmap, _previous;

        public OutgoingPicture(Pill pill, RectI window, bool top)
        {
            _top = top;
            _x = window.Left + pill.Rect.Left;
            _y = window.Top + pill.Rect.Top;
            _width = pill.Rect.Width;
            _height = pill.Rect.Height;
            // The screen edge it leaves through, and how far until it is entirely past it.
            _edge = top ? window.Top : window.Bottom;
            _travel = top ? _y + _height - _edge : _edge - _y;

            // Copy the pill off the screen, keeping only what lies inside its rounded outline.
            using var shot = new Bitmap(_width, _height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(shot))
                g.CopyFromScreen(_x, _y, 0, 0, shot.Size);

            using var shaped = new Bitmap(_width, _height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(shaped))
            {
                g.Clear(Color.Transparent);
                if (pill.Radius > 0)
                {
                    // Same call the real pill is built with, so the outline matches pixel for pixel.
                    nint outline = Win32.CreateRoundRectRgn(0, 0, _width + 1, _height + 1, pill.Radius * 2, pill.Radius * 2);
                    try
                    {
                        using var clip = Region.FromHrgn(outline);
                        g.SetClip(clip, CombineMode.Replace);
                    }
                    finally
                    {
                        Win32.DeleteObject(outline);
                    }
                }
                g.DrawImageUnscaled(shot, 0, 0);
            }

            _bitmap = shaped.GetHbitmap(Color.FromArgb(0));
            _memoryDc = Win32.CreateCompatibleDC(0);
            _previous = Win32.SelectObject(_memoryDc, _bitmap);

            _form = new OverlayForm(layered: true, new Rectangle(_x, _y, _width, _height));
            _ = _form.Handle;
            SetProgress(0);
            _form.Show();
        }

        public void SetProgress(double progress)
        {
            int offset = (int)Math.Round(progress * _travel);

            // Whatever has passed the screen edge is cut off rather than drawn beyond it.
            int skip, visible, y;
            if (_top)
            {
                int movedTop = _y - offset;
                skip = Math.Max(0, _edge - movedTop);      // rows already above the edge
                visible = _height - skip;
                y = movedTop + skip;
            }
            else
            {
                skip = 0;
                visible = Math.Min(_height, _travel - offset);
                y = _y + offset;
            }

            if (visible <= 0)
            {
                Win32.ShowWindow(_form.Handle, Win32.SW_HIDE);
                return;
            }
            var destination = new Win32.POINT { X = _x, Y = y };
            var size = new Win32.SIZE { Cx = _width, Cy = visible };
            var source = new Win32.POINT { X = 0, Y = skip };
            var blend = new Win32.BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 /* per-pixel alpha */ };
            Win32.UpdateLayeredWindow(_form.Handle, 0, ref destination, ref size, _memoryDc, ref source, 0,
                                      ref blend, Win32.ULW_ALPHA);
        }

        public void Dispose()
        {
            _form.Dispose();
            if (_memoryDc != 0)
            {
                Win32.SelectObject(_memoryDc, _previous);
                Win32.DeleteDC(_memoryDc);
                _memoryDc = 0;
            }
            if (_bitmap != 0)
            {
                Win32.DeleteObject(_bitmap);
                _bitmap = 0;
            }
        }
    }

    /// <summary>
    /// Hides the real, already-placed incoming pill behind a picture of what was there before,
    /// and shows a live thumbnail of that pill sliding up on top of the picture.
    /// </summary>
    private sealed class IncomingCover : IDisposable
    {
        private readonly OverlayForm _form;
        private readonly Bitmap _background;
        private readonly Pill _pill;
        private readonly int _width, _height, _travel;
        private readonly bool _top;
        private nint _thumbnail;

        public IncomingCover(Pill pill, RectI window, bool top)
        {
            _pill = pill;
            _top = top;
            _width = pill.Rect.Width;
            _height = window.Height;
            // From just beyond the screen edge to its place.
            _travel = top ? pill.Rect.Bottom : window.Height - pill.Rect.Top;

            var bounds = new Rectangle(window.Left + pill.Rect.Left, window.Top, _width, _height);
            _background = new Bitmap(_width, _height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(_background))
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, _background.Size);

            _form = new OverlayForm(layered: false, bounds)
            {
                BackgroundImage = _background,
                BackgroundImageLayout = ImageLayout.None,
            };
            _form.Show();
            _form.Update(); // paint now
        }

        public void Attach(nint taskbar)
        {
            int hr = Win32.DwmRegisterThumbnail(_form.Handle, taskbar, out _thumbnail);
            if (hr != 0) throw new InvalidOperationException($"DwmRegisterThumbnail failed 0x{hr:X8}");
            SetProgress(0);
        }

        public void SetProgress(double progress)
        {
            if (_thumbnail == 0) return;
            int offset = (int)Math.Round((1 - progress) * _travel);
            if (_top) offset = -offset; // comes down from above instead of up from below
            var props = new Win32.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_RECTSOURCE | Win32.DWM_TNP_OPACITY
                          | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_SOURCECLIENTAREAONLY,
                // The pill's column of the taskbar, full height, drawn shifted by `offset` pixels.
                rcSource = new Win32.RECT { Left = _pill.Rect.Left, Top = 0, Right = _pill.Rect.Right, Bottom = _height },
                rcDestination = new Win32.RECT { Left = 0, Top = offset, Right = _width, Bottom = _height + offset },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = true,
            };
            Win32.DwmUpdateThumbnailProperties(_thumbnail, ref props);
        }

        public void Dispose()
        {
            if (_thumbnail != 0)
            {
                Win32.DwmUnregisterThumbnail(_thumbnail);
                _thumbnail = 0;
            }
            _form.Dispose();
            _background.Dispose();
        }
    }
}
