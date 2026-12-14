namespace Win11Docker.Taskbar;

/// <summary>
/// Moves the pills smoothly from one shape to the next. Every edge of every pill (left, right,
/// top, bottom) and its corner radius glides on its own towards where it should be, so:
///
///   - an icon added or removed: the pill widens or narrows smoothly;
///   - the icons moving as a block (taskbar alignment switched between centre and left): the
///     pill glides across, both edges together;
///   - a window maximised or restored: the pills spread out into the full bar and back.
///
/// Edges that move outwards (more taskbar shown) start at once and move quickly, so new icons
/// are not left outside for long. Edges that move inwards wait a moment and move more gently,
/// so icons that the taskbar itself is still sliding into place are not cut off.
///
/// Pills are matched to their previous selves by kind (and by order within a kind). A pill
/// that is new grows out of its own centre; a pill that is gone shrinks into its centre.
/// Pure: the caller supplies the time, so it can be tested without a clock.
/// </summary>
public sealed class PillAnimator
{
    /// <summary>Outward edge movement (more taskbar shown).</summary>
    public int GrowMs { get; set; } = 220;

    /// <summary>Outward edge movement while icons are flying (alignment switch): they are fast.</summary>
    public int UrgentGrowMs { get; set; } = 90;

    /// <summary>Inward edge movement (less taskbar shown).</summary>
    public int ShrinkMs { get; set; } = 280;

    /// <summary>
    /// An inward movement starts only once the edge's target has stayed put this long. While
    /// icons are added or removed the taskbar reports sizes that jump back and forth (for
    /// example the final size first and the sliding icons half a second later), so shrinking
    /// on every reading would make the pill wobble and cut off icons that are still sliding.
    /// </summary>
    public int ShrinkDelayMs { get; set; } = 150;

    /// <summary>
    /// The shortest wait before an inward movement. When an app closes, the taskbar reports the
    /// icons at their final places about half a second before they visibly slide there, so a
    /// shorter wait would cut into icons that are still on their way.
    /// </summary>
    public int ShrinkMinHoldMs { get; set; } = 600;

    /// <summary>The longest an inward movement is held back by a target that keeps changing.</summary>
    public int ShrinkHoldMaxMs { get; set; } = 1200;

    /// <summary>Shortest and longest time for a pill gliding across as a block.</summary>
    public int MoveMinMs { get; set; } = 260;
    public int MoveMaxMs { get; set; } = 480;

    /// <summary>Duration of a known-final change such as a window being maximised or restored.</summary>
    public int SettledMs { get; set; } = 300;

    /// <summary>Both side edges must travel at least this far for a move to count as the whole pill gliding.</summary>
    public int BlockMoveMinPx { get; set; } = 100;

    private readonly List<Track> _tracks = new();
    private bool _primed;
    private bool _settled;
    private bool _urgent;

    /// <summary>True while any pill is still on its way.</summary>
    public bool IsAnimating { get; private set; }

    /// <summary>Forget the current shape: the next update appears at once, without motion.</summary>
    public void Reset()
    {
        _tracks.Clear();
        _primed = false;
        IsAnimating = false;
    }

    /// <param name="settled">
    /// The new shape is known to be final (for example a window was just maximised or restored),
    /// so inward movements may start at once instead of waiting for the taskbar to settle.
    /// </param>
    /// <param name="urgent">Icons are flying across the taskbar: widen fast enough to stay ahead of them.</param>
    public IReadOnlyList<Pill> Update(IReadOnlyList<Pill> target, long now, bool settled = false, bool urgent = false)
    {
        _settled = settled;
        _urgent = urgent;
        if (!_primed)
        {
            _tracks.Clear();
            foreach (var p in target) _tracks.Add(Track.Fixed(p));
            _primed = true;
            IsAnimating = false;
            return target;
        }

        Retarget(target, now);

        var result = new List<Pill>(_tracks.Count);
        IsAnimating = false;
        foreach (var t in _tracks.ToList())
        {
            var pill = t.At(now, out bool moving);
            IsAnimating |= moving;
            if (!moving && t.Leaving)
            {
                _tracks.Remove(t);
                continue;
            }
            if (!pill.Rect.IsEmpty) result.Add(pill);
        }
        return result;
    }

    private void Retarget(IReadOnlyList<Pill> target, long now)
    {
        var matched = new HashSet<Track>();

        foreach (var group in target.GroupBy(p => p.Kind))
        {
            var wanted = group.OrderBy(p => p.Rect.Left).ToList();
            var existing = _tracks.Where(t => t.Kind == group.Key && !t.Leaving)
                                  .OrderBy(t => t.Goal.Rect.Left).ToList();

            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < existing.Count)
                {
                    existing[i].MoveTo(wanted[i], now, this);
                    matched.Add(existing[i]);
                }
                else
                {
                    var born = Track.Collapsed(wanted[i]);
                    born.MoveTo(wanted[i], now, this);
                    _tracks.Add(born);
                    matched.Add(born);
                }
            }
        }

        foreach (var t in _tracks)
        {
            if (matched.Contains(t) || t.Leaving) continue;
            t.Leave(now, this);
        }
    }

    /// <summary>One pill on its way: five values, each with its own motion.</summary>
    private sealed class Track
    {
        private readonly Motion _left = new(), _top = new(), _right = new(), _bottom = new(), _radius = new();

        private Track(Pill goal)
        {
            Kind = goal.Kind;
            Goal = goal;
        }

        public SegmentKind Kind { get; }
        public Pill Goal { get; private set; }
        public bool Leaving { get; private set; }

        public static Track Fixed(Pill p)
        {
            var t = new Track(p);
            t._left.Set(p.Rect.Left);
            t._top.Set(p.Rect.Top);
            t._right.Set(p.Rect.Right);
            t._bottom.Set(p.Rect.Bottom);
            t._radius.Set(p.Radius);
            return t;
        }

        /// <summary>A pill of zero width at the centre of where it is going to be.</summary>
        public static Track Collapsed(Pill p)
        {
            var t = Fixed(p);
            double centre = (p.Rect.Left + p.Rect.Right) / 2.0;
            t._left.Set(centre);
            t._right.Set(centre);
            return t;
        }

        public void MoveTo(Pill goal, long now, PillAnimator a)
        {
            Goal = goal;
            var r = goal.Rect;

            double dl = r.Left - _left.EndValue;
            double dr = r.Right - _right.EndValue;

            // Both side edges travelling the same way by about the same, large amount: the pill
            // is moving as a block (alignment change). Glide both together so it keeps its width.
            // Small shifts (an icon's width or so) happen while icons are added or removed and
            // are better treated edge by edge.
            bool block = Math.Abs(dl) >= a.BlockMoveMinPx && Math.Abs(dr) >= a.BlockMoveMinPx
                         && Math.Sign(dl) == Math.Sign(dr)
                         && Math.Abs(dl - dr) <= Math.Max(Math.Abs(dl), Math.Abs(dr)) * 0.5;
            if (block)
            {
                int ms = Math.Clamp(a.MoveMinMs + (int)(Math.Max(Math.Abs(dl), Math.Abs(dr)) * 0.25),
                                    a.MoveMinMs, a.MoveMaxMs);
                _left.Glide(r.Left, now, ms, 0, Ease.InOut);
                _right.Glide(r.Right, now, ms, 0, Ease.InOut);
            }
            else
            {
                Edge(_left, r.Left, outwardIsLower: true, now, a);
                Edge(_right, r.Right, outwardIsLower: false, now, a);
            }

            Edge(_top, r.Top, outwardIsLower: true, now, a);
            Edge(_bottom, r.Bottom, outwardIsLower: false, now, a);
            // A smaller radius shows more of the bar (corners fill in), so it counts as outward.
            Edge(_radius, goal.Radius, outwardIsLower: true, now, a);
        }

        public void Leave(long now, PillAnimator a)
        {
            Leaving = true;
            double centre = (_left.Value(now) + _right.Value(now)) / 2.0;
            _left.Glide(centre, now, a.ShrinkMs, 0, Ease.InOut);
            _right.Glide(centre, now, a.ShrinkMs, 0, Ease.InOut);
        }

        public Pill At(long now, out bool moving)
        {
            moving = _left.Busy(now) || _top.Busy(now) || _right.Busy(now) || _bottom.Busy(now) || _radius.Busy(now);
            int l = Round(_left.Value(now)), rr = Round(_right.Value(now));
            int t = Round(_top.Value(now)), b = Round(_bottom.Value(now));
            int radius = Math.Max(0, Round(_radius.Value(now)));
            radius = Math.Min(radius, Math.Max(0, Math.Min(rr - l, b - t) / 2));
            return new Pill(Kind, new RectI(l, t, rr, b), radius);
        }

        private static void Edge(Motion m, double to, bool outwardIsLower, long now, PillAnimator a)
        {
            if (Math.Abs(to - m.EndValue) < 0.5) return;
            if (a._settled)
            {
                // A known-final change (maximise / restore), often across most of the screen:
                // ease in and out so it does not leap on the first frame.
                m.Glide(to, now, a.SettledMs, 0, Ease.InOut);
                return;
            }
            // Which way the edge would actually travel on screen, from where it is now (not
            // from where it was last heading: a pill waiting to shrink by 25 px that is then
            // told to shrink by only 20 is still shrinking and must keep its pause).
            double current = m.Value(now);
            bool outward = outwardIsLower ? to < current : to > current;
            if (outward)
            {
                m.HoldSince = null;
                m.Glide(to, now, a._urgent ? a.UrgentGrowMs : a.GrowMs, 0, Ease.Out);
                return;
            }

            bool movingInward = m.Busy(now) && m.PauseLeft(now) == 0
                                && (outwardIsLower ? m.EndValue > m.StartValue : m.EndValue < m.StartValue);
            if (movingInward)
            {
                // Already on its way in: carry on towards the new target without stopping.
                m.Glide(to, now, a.ShrinkMs, 0, Ease.Out);
                return;
            }

            // Not moving yet: wait at least the minimum hold from the first inward request, and
            // until the target has stayed put for a moment, but never longer than the cap.
            if (!m.Busy(now)) m.HoldSince = null; // a wait from an earlier, finished move does not count
            long since = m.HoldSince ??= now;
            long holdEnd = Math.Max(now + a.ShrinkDelayMs, since + a.ShrinkMinHoldMs);
            holdEnd = Math.Min(holdEnd, since + a.ShrinkHoldMaxMs);
            m.Glide(to, now, a.ShrinkMs, (int)Math.Max(0, holdEnd - now), Ease.InOut);
        }

        private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
    }

    private enum Ease { Out, InOut }

    /// <summary>One value moving from where it is to a goal over a set time.</summary>
    private sealed class Motion
    {
        private double _from, _to;
        private long _start;
        private int _delay, _duration;
        private Ease _ease;

        public double EndValue => _to;
        public double StartValue => _from;

        /// <summary>When the current wait before an inward move began (null when not waiting).</summary>
        public long? HoldSince { get; set; }

        public void Set(double v)
        {
            _from = _to = v;
            _duration = 0;
            _delay = 0;
        }

        public void Glide(double to, long now, int duration, int delay, Ease ease)
        {
            if (delay == 0) HoldSince = null;
            _from = Value(now);
            _to = to;
            _start = now;
            _duration = Math.Max(1, duration);
            _delay = Math.Max(0, delay);
            _ease = ease;
        }

        public bool Busy(long now) => _from != _to && now < _start + _delay + _duration;

        /// <summary>How much of the pause before moving is still to come.</summary>
        public int PauseLeft(long now) => (int)Math.Max(0, _start + _delay - now);

        public double Value(long now)
        {
            if (_from == _to || _duration <= 0) return _to;
            double t = (now - _start - _delay) / (double)_duration;
            if (t <= 0) return _from;
            if (t >= 1) return _to;
            double k = _ease == Ease.Out
                ? 1 - Math.Pow(1 - t, 3)
                : t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            return _from + (_to - _from) * k;
        }
    }
}
