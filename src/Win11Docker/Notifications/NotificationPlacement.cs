using System.Text.Json.Serialization;
using Win11Docker.Taskbar;

namespace Win11Docker.Notifications;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    /// <summary>Where Windows puts them anyway: the app leaves them alone.</summary>
    BottomRight,
    /// <summary>Centred along the top; they drop down from the top screen edge.</summary>
    TopCenter,
}

/// <summary>The screen edge a pop-up slides in through and its cards leave through.</summary>
public enum SlideEdge
{
    /// <summary>Windows' own slide, from and to the right, inside the pop-up window.</summary>
    None,
    Left,
    Top,
}

/// <summary>Pure maths for where a notification pop-up window goes.</summary>
public static class NotificationPlacement
{
    /// <summary>
    /// The gap Windows leaves between its pop-up and the bottom-right corner of the work area, so
    /// the same gap can be kept in the other corners. Null when the window is not where Windows
    /// normally puts it (then the last good gap, or <see cref="DefaultGap"/>, is used). Windows'
    /// gap is small; a bigger one is a moment in between (Windows moves the window up before making
    /// it taller for another notification), so anything past 40 px is not taken for a gap.
    /// </summary>
    public static (int X, int Y)? GapFromHome(RectI window, RectI work, int dpi)
    {
        int x = work.Right - window.Right, y = work.Bottom - window.Bottom;
        int limit = Scale(40, dpi);
        return x >= 0 && y >= 0 && x <= limit && y <= limit ? (x, y) : null;
    }

    public static (int X, int Y) DefaultGap(int dpi) => (Scale(12, dpi), Scale(12, dpi));

    /// <summary>
    /// How far a pop-up in a top position is raised. Windows' pop-up window leaves more empty room
    /// above its first card (30 px at 100 %) than beside it (16 px), so without this the cards sit
    /// noticeably further from the top edge than from the side. Raised, they are 16 px from both.
    /// </summary>
    public static int TopLift(int dpi) => Scale(14, dpi);

    /// <summary>
    /// Top-left position for a window of this size in the chosen corner. In the top positions the
    /// window goes <paramref name="topLift"/> higher (see <see cref="TopLift"/>).
    /// </summary>
    public static (int X, int Y) Target(RectI window, RectI work, (int X, int Y) gap, NotificationCorner corner,
                                        int topLift = 0)
    {
        int x = corner switch
        {
            NotificationCorner.TopLeft or NotificationCorner.BottomLeft => work.Left + gap.X,
            NotificationCorner.TopCenter => work.Left + (work.Width - window.Width) / 2,
            _ => work.Right - gap.X - window.Width,
        };
        bool top = corner is NotificationCorner.TopLeft or NotificationCorner.TopRight or NotificationCorner.TopCenter;
        int y = top ? work.Top + gap.Y - topLift : work.Bottom - gap.Y - window.Height;
        return (x, y);
    }

    /// <summary>
    /// Pop-ups in the left corners slide in from the left screen edge instead of Windows' right;
    /// at the top centre they drop down from the top edge. Their cards leave the same way.
    /// </summary>
    public static SlideEdge SlideEdgeFor(NotificationCorner corner) => corner switch
    {
        NotificationCorner.TopLeft or NotificationCorner.BottomLeft => SlideEdge.Left,
        NotificationCorner.TopCenter => SlideEdge.Top,
        _ => SlideEdge.None,
    };

    /// <summary>Position along the slide: <paramref name="progress"/> 0..1, eased out (fast, then settling).</summary>
    public static int SlidePosition(int from, int to, double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        return (int)Math.Round(from + (to - from) * eased);
    }

    private static int Scale(int logical, int dpi) => (int)Math.Round(logical * (dpi <= 0 ? 96 : dpi) / 96.0);
}
