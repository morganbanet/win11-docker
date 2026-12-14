namespace Win11Docker.Taskbar;

/// <summary>Integer rectangle. Right and Bottom are exclusive.</summary>
public readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public RectI Offset(int dx, int dy) => new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public static RectI Union(RectI a, RectI b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        return new RectI(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top),
                         Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
    }

    public override string ToString() => $"({Left},{Top},{Right},{Bottom})";
}

public enum SegmentKind
{
    /// <summary>Start button and task buttons.</summary>
    Apps,
    /// <summary>System tray: overflow chevron, tray icons, clock, notifications, show desktop.</summary>
    Tray,
    /// <summary>Anything else that sits apart on the taskbar (for example a far-left Widgets button).</summary>
    Other,
}

/// <summary>
/// A measured run of taskbar content. Left/Right are x offsets relative to the taskbar window's
/// left edge, in physical pixels.
/// </summary>
public readonly record struct Segment(SegmentKind Kind, int Left, int Right)
{
    public int Width => Right - Left;
}

/// <summary>What was measured on one taskbar.</summary>
public sealed class TaskbarLayout
{
    public TaskbarLayout(IReadOnlyList<Segment> segments, bool iconsInFlight = false)
    {
        Segments = segments;
        IconsInFlight = iconsInFlight;
    }

    public IReadOnlyList<Segment> Segments { get; }

    /// <summary>
    /// The app icons were found in several separate groups: the taskbar is flying them to new
    /// places (alignment switched). The apps segment then spans from the first icon to the last.
    /// </summary>
    public bool IconsInFlight { get; }

    public bool SameAs(TaskbarLayout? other) =>
        other is not null && Segments.SequenceEqual(other.Segments);

    public override string ToString() =>
        string.Join(" ", Segments.Select(s => $"{s.Kind}[{s.Left}..{s.Right}]"));
}

/// <summary>
/// One piece of the taskbar window that stays visible. Rect is relative to the taskbar window's
/// top-left corner; Radius is the corner radius in physical pixels (0 = square corners).
/// </summary>
public readonly record struct Pill(SegmentKind Kind, RectI Rect, int Radius);
