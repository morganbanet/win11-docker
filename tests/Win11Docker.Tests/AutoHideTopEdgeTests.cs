using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

/// <summary>The same auto-hide behaviour with the taskbar docked at the top of the monitor.</summary>
public class AutoHideTopEdgeTests
{
    private static readonly RectI Monitor = new(0, 0, 3440, 1440);
    private static readonly RectI Shown = new(0, 0, 3440, 48);
    private static readonly RectI Hidden = new(0, -46, 3440, 2); // 2 px left on screen at the top

    private static readonly Pill AppsPill = new(SegmentKind.Apps, new RectI(1296, 3, 2145, 45), 16);
    private static readonly Pill TrayPill = new(SegmentKind.Tray, new RectI(3160, 3, 3437, 45), 16);
    private static readonly Pill[] Pills = { AppsPill, TrayPill };

    // While hidden at the top, the rows left on screen are the window's bottom rows.
    private static readonly Pill AppsStrip = new(SegmentKind.Apps, new RectI(1296 + 16, 44, 2145 - 16, 48), 0);
    private static readonly Pill TrayStrip = new(SegmentKind.Tray, new RectI(3160 + 16, 44, 3437 - 16, 48), 0);

    private const int EdgeY = 0;
    private const int OverApps = 1700;
    private const int OverTray = 3300;
    private const int InGap = 2600;

    private static AutoHideInput Input(RectI window, int x, int y) =>
        new(true, true, window, Monitor, x, y, 1.0);

    [Fact]
    public void Dock_edge_is_read_from_where_the_window_sits()
    {
        Assert.True(AutoHideController.IsDockedTop(Shown, Monitor));
        Assert.True(AutoHideController.IsDockedTop(Hidden, Monitor));
        Assert.False(AutoHideController.IsDockedTop(new RectI(0, 1392, 3440, 1440), Monitor));
        Assert.False(AutoHideController.IsDockedTop(new RectI(0, 1438, 3440, 1486), Monitor));
        // A monitor that does not start at 0 (second monitor, placed lower).
        var lower = new RectI(3440, 300, 5360, 1380);
        Assert.True(AutoHideController.IsDockedTop(new RectI(3440, 254, 5360, 302), lower));
        Assert.False(AutoHideController.IsDockedTop(new RectI(3440, 1378, 5360, 1426), lower));
    }

    [Fact]
    public void Hidden_at_the_top_is_recognised_and_strips_sit_on_the_bottom_rows()
    {
        var c = new AutoHideController();

        var result = c.Update(Input(Hidden, 500, 700), Pills);

        Assert.True(c.IsHidden);
        Assert.True(c.DockedTop);
        Assert.Equal(new[] { AppsPill, AppsStrip, TrayPill, TrayStrip }, result);
    }

    [Fact]
    public void Shown_at_the_top_is_not_mistaken_for_hidden()
    {
        var c = new AutoHideController();

        c.Update(Input(Shown, 500, 700), Pills);

        Assert.False(c.IsHidden);
    }

    [Fact]
    public void Touching_the_top_edge_at_the_apps_leaves_only_the_apps_pill()
    {
        var c = new AutoHideController();

        var hidden = c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        var shown = c.Update(Input(Shown, OverApps, 20), Pills);

        Assert.Equal(new[] { AppsPill, AppsStrip }, hidden);
        Assert.Equal(new[] { AppsPill }, shown);
    }

    [Fact]
    public void Touching_the_top_edge_at_the_tray_leaves_only_the_tray_pill()
    {
        var c = new AutoHideController();

        var hidden = c.Update(Input(Hidden, OverTray, EdgeY), Pills);

        Assert.Equal(new[] { TrayPill, TrayStrip }, hidden);
    }

    [Fact]
    public void The_bottom_of_the_screen_does_nothing_for_a_top_taskbar()
    {
        var c = new AutoHideController();

        var result = c.Update(Input(Hidden, OverApps, 1439), Pills);

        Assert.Equal(new[] { AppsPill, AppsStrip, TrayPill, TrayStrip }, result);
        Assert.Null(c.ShownKind);
    }

    [Fact]
    public void Moving_to_the_other_pill_along_the_top_edge_reports_a_swap()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, InGap, 10), Pills);

        var result = c.Update(Input(Shown, OverTray, 5), Pills);

        Assert.Equal(new[] { TrayPill }, result);
        Assert.Equal((SegmentKind.Apps, SegmentKind.Tray), c.TakeSwap());
    }

    [Fact]
    public void Revealed_without_the_mouse_shows_every_pill()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, 500, 700), Pills);

        Assert.Equal(Pills, c.Update(Input(Shown, 500, 700), Pills));
    }
}
