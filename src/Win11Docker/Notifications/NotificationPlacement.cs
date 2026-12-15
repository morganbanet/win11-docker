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

    /// <summary>Top-left position for a window of this size in the chosen corner.</summary>
    public static (int X, int Y) Target(RectI window, RectI work, (int X, int Y) gap, NotificationCorner corner)
    {
        bool left = corner is NotificationCorner.TopLeft or NotificationCorner.BottomLeft;
        bool top = corner is NotificationCorner.TopLeft or NotificationCorner.TopRight;
        int x = left ? work.Left + gap.X : work.Right - gap.X - window.Width;
        int y = top ? work.Top + gap.Y : work.Bottom - gap.Y - window.Height;
        return (x, y);
    }

    /// <summary>Pop-ups in the left corners slide in from the left screen edge instead of Windows' right.</summary>
    public static bool SlidesFromLeft(NotificationCorner corner) =>
        corner is NotificationCorner.TopLeft or NotificationCorner.BottomLeft;

    /// <summary>X during the slide: <paramref name="progress"/> 0..1, eased out (fast, then settling).</summary>
    public static int SlideX(int fromX, int toX, double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        return (int)Math.Round(fromX + (toX - fromX) * eased);
    }

    private static int Scale(int logical, int dpi) => (int)Math.Round(logical * (dpi <= 0 ? 96 : dpi) / 96.0);
}
