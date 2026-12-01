namespace Win11Docker.Taskbar;

/// <summary>Everything the auto-hide logic needs to know for one tick. Screen coordinates.</summary>
public readonly record struct AutoHideInput(
    bool AutoHideOn,
    bool SeparateReveal,
    RectI Window,
    RectI Monitor,
    int CursorX,
    int CursorY,
    double Scale);

/// <summary>
/// Decides which pills exist while Windows' own taskbar auto-hide is on. Windows keeps doing the
/// hiding and sliding; this only chooses what part of the taskbar window is there.
///
/// Windows slides the taskbar in visually *before* it reports the window at its new position,
/// so whatever should appear has to be in the window region already while the taskbar still
/// counts as hidden. Therefore, while hidden the region holds full pills (off-screen, beyond
/// the monitor edge) plus a thin strip on the edge rows of each, which is the only part on
/// screen and is what the mouse touches to trigger the reveal:
///
///   - cursor on the screen edge at a pill: only that pill (and its strip) exists, so only
///     that pill slides in;
///   - cursor elsewhere: every pill exists, so a reveal without the mouse (Win key,
///     notification) brings them all in.
///
/// Works for a taskbar docked at the bottom or at the top of its monitor; which one is read
/// from where the window sits.
/// </summary>
public sealed class AutoHideController
{
    private bool _latchAll;
    private SegmentKind? _latchKind;

    private (SegmentKind From, SegmentKind To)? _swap;

    /// <summary>Logical pixels added left and right of a pill to form its hover zone.</summary>
    public int ZonePad { get; set; } = 4;

    /// <summary>Logical height of the strip kept on the top rows of a pill while hidden.</summary>
    public int StripThickness { get; set; } = 4;

    public bool IsHidden { get; private set; }

    /// <summary>True when the taskbar is docked at the top of its monitor (as of the last update).</summary>
    public bool DockedTop { get; private set; }

    /// <summary>Whether a taskbar window sits in the upper half of its monitor.</summary>
    public static bool IsDockedTop(RectI window, RectI monitor) =>
        window.Top + window.Bottom < monitor.Top + monitor.Bottom;

    /// <summary>Kind of the single pill currently selected, or null when all are.</summary>
    public SegmentKind? ShownKind => _latchAll ? null : _latchKind;

    public void Reset()
    {
        _latchAll = false;
        _latchKind = null;
        IsHidden = false;
        _swap = null;
    }

    public IReadOnlyList<Pill> Update(in AutoHideInput i, IReadOnlyList<Pill> pills)
    {
        if (!i.AutoHideOn)
        {
            Reset();
            return pills;
        }

        double scale = i.Scale;
        int Px(int logical) => (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);

        int height = i.Window.Height;
        int zonePad = Px(ZonePad);
        bool top = DockedTop = IsDockedTop(i.Window, i.Monitor);

        // How many of the window's rows are on the monitor.
        int visible = Math.Clamp(top ? i.Window.Bottom - i.Monitor.Top : i.Monitor.Bottom - i.Window.Top,
                                 0, height);

        // The cursor is "in the band" when it is over the rows the shown taskbar occupies.
        int bandTop = top ? i.Monitor.Top : i.Monitor.Bottom - height;
        bool inBand = i.CursorX >= i.Window.Left && i.CursorX < i.Window.Right
                      && i.CursorY >= bandTop && i.CursorY < bandTop + height;

        Pill? hit = null;
        if (inBand)
        {
            int cx = i.CursorX - i.Window.Left;
            foreach (var p in pills)
            {
                if (cx >= p.Rect.Left - zonePad && cx < p.Rect.Right + zonePad)
                {
                    hit = p;
                    break;
                }
            }
        }

        IsHidden = visible <= Math.Max(Px(StripThickness), height / 8);

        if (IsHidden)
        {
            // Choose now what will rise; the slide starts before we are told about it.
            _swap = null;
            _latchAll = false;
            if (!i.SeparateReveal) _latchKind = null;
            else if (hit is not null) _latchKind = hit.Value.Kind;
            else if (!inBand) _latchKind = null;
            // (in the band but between pills: keep the pill chosen on the way there)

            int stripHeight = Math.Min(height, Math.Max(visible, Px(StripThickness)));
            return WithStrips(Select(pills), stripHeight, height, top);
        }

        if (!i.SeparateReveal) return pills;

        if (hit is not null && !_latchAll)
        {
            // The taskbar is up showing one pill and the cursor reached another pill's edge.
            // Windows plays no animation for this; report it so the caller can play one.
            if (_latchKind is { } previous && previous != hit.Value.Kind
                && pills.Any(p => p.Kind == previous))
            {
                _swap = (previous, hit.Value.Kind);
            }
            _latchKind = hit.Value.Kind;
        }
        else if (_latchKind is null)
        {
            _latchAll = true;
        }

        return _latchAll ? pills : Select(pills);
    }

    /// <summary>
    /// The pill change (from one kind to another, with the taskbar up) decided by the latest
    /// <see cref="Update"/>, if any. Returned once.
    /// </summary>
    public (SegmentKind From, SegmentKind To)? TakeSwap()
    {
        var swap = _swap;
        _swap = null;
        return swap;
    }

    private IReadOnlyList<Pill> Select(IReadOnlyList<Pill> pills)
    {
        if (_latchKind is not { } kind) return pills;
        var chosen = pills.Where(p => p.Kind == kind).ToList();
        return chosen.Count > 0 ? chosen : pills;
    }

    /// <summary>
    /// Adds, for each pill, a square strip on the window rows that stay on screen while hidden:
    /// the top rows for a bottom taskbar, the bottom rows for a top taskbar. The strip continues
    /// the pill's flat edge (inset by the corner radius so it never fills in the rounded corners).
    /// </summary>
    private static IReadOnlyList<Pill> WithStrips(IReadOnlyList<Pill> pills, int stripHeight, int height, bool top)
    {
        var list = new List<Pill>(pills.Count * 2);
        foreach (var p in pills)
        {
            list.Add(p);
            int from = top ? height - stripHeight : 0;
            var strip = new RectI(p.Rect.Left + p.Radius, from, p.Rect.Right - p.Radius, from + stripHeight);
            if (!strip.IsEmpty) list.Add(new Pill(p.Kind, strip, 0));
        }
        return list;
    }
}
