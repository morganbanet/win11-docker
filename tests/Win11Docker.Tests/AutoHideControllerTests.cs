using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class AutoHideControllerTests
{
    private static readonly RectI Monitor = new(0, 0, 3440, 1440);
    private static readonly RectI Shown = new(0, 1392, 3440, 1440);
    private static readonly RectI Hidden = new(0, 1438, 3440, 1486); // 2 px left on screen

    private static readonly Pill AppsPill = new(SegmentKind.Apps, new RectI(1296, 3, 2145, 45), 16);
    private static readonly Pill TrayPill = new(SegmentKind.Tray, new RectI(3160, 3, 3437, 45), 16);
    private static readonly Pill[] Pills = { AppsPill, TrayPill };

    // The strip kept on the window's top rows while hidden: above the pill's flat top edge.
    private static readonly Pill AppsStrip = new(SegmentKind.Apps, new RectI(1296 + 16, 0, 2145 - 16, 4), 0);
    private static readonly Pill TrayStrip = new(SegmentKind.Tray, new RectI(3160 + 16, 0, 3437 - 16, 4), 0);

    private const int EdgeY = 1439;
    private const int OverApps = 1700;
    private const int OverTray = 3300;
    private const int InGap = 2600;

    private static AutoHideInput Input(RectI window, int x, int y, bool autoHide = true, bool separate = true) =>
        new(autoHide, separate, window, Monitor, x, y, 1.0);

    [Fact]
    public void With_auto_hide_off_pills_pass_through()
    {
        var c = new AutoHideController();

        Assert.Equal(Pills, c.Update(Input(Shown, OverApps, EdgeY, autoHide: false), Pills));
        Assert.False(c.IsHidden);
    }

    [Fact]
    public void Hidden_with_the_cursor_away_keeps_every_pill_ready_plus_its_strip()
    {
        var c = new AutoHideController();

        var result = c.Update(Input(Hidden, 100, 100), Pills);

        Assert.True(c.IsHidden);
        // Full pills are in the region already (off-screen) so a reveal slides them up whole.
        Assert.Equal(new[] { AppsPill, AppsStrip, TrayPill, TrayStrip }, result);
    }

    [Fact]
    public void Hidden_with_the_cursor_on_the_edge_under_the_apps_leaves_only_the_apps_pill()
    {
        var c = new AutoHideController();

        var result = c.Update(Input(Hidden, OverApps, EdgeY), Pills);

        // The tray pill and its strip are gone before the slide starts, so nothing rises there.
        Assert.Equal(new[] { AppsPill, AppsStrip }, result);
        Assert.Equal(SegmentKind.Apps, c.ShownKind);
    }

    [Fact]
    public void Hidden_with_the_cursor_on_the_edge_under_the_tray_leaves_only_the_tray_pill()
    {
        var c = new AutoHideController();

        var result = c.Update(Input(Hidden, OverTray, EdgeY), Pills);

        Assert.Equal(new[] { TrayPill, TrayStrip }, result);
    }

    [Fact]
    public void Once_shown_the_strip_goes_and_only_the_hovered_pill_remains()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);

        var shown = c.Update(Input(Shown, OverApps, 1420), Pills);

        Assert.Equal(new[] { AppsPill }, shown);
    }

    [Fact]
    public void The_choice_survives_the_cursor_drifting_off_the_zone_during_the_slide()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);

        // Still reported hidden (the slide is under way), cursor now on the edge between pills.
        var during = c.Update(Input(Hidden, InGap, EdgeY), Pills);
        var shown = c.Update(Input(Shown, InGap, EdgeY), Pills);

        Assert.Equal(new[] { AppsPill, AppsStrip }, during);
        Assert.Equal(new[] { AppsPill }, shown);
    }

    [Fact]
    public void Leaving_the_edge_while_still_hidden_makes_every_pill_ready_again()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);

        var result = c.Update(Input(Hidden, OverApps, 900), Pills);

        Assert.Equal(new[] { AppsPill, AppsStrip, TrayPill, TrayStrip }, result);
        Assert.Null(c.ShownKind);
    }

    [Fact]
    public void The_shown_pill_stays_when_the_cursor_leaves_its_zone()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);

        // Into the gap between the pills, then up and away (for example into a jump list).
        Assert.Equal(new[] { AppsPill }, c.Update(Input(Shown, InGap, 1420), Pills));
        Assert.Equal(new[] { AppsPill }, c.Update(Input(Shown, OverApps, 900), Pills));
    }

    [Fact]
    public void Hovering_the_other_zone_while_shown_switches_to_that_pill_and_reports_the_swap()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);
        Assert.Null(c.TakeSwap());

        var result = c.Update(Input(Shown, OverTray, EdgeY), Pills);

        // The region goes straight to its final shape; the slide is played by SwapOverlay.
        Assert.Equal(new[] { TrayPill }, result);
        Assert.Equal((SegmentKind.Apps, SegmentKind.Tray), c.TakeSwap());
        Assert.Null(c.TakeSwap()); // reported once
    }

    [Fact]
    public void Staying_on_the_same_pill_reports_no_swap()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);

        c.Update(Input(Shown, OverApps + 50, 1420), Pills);
        c.Update(Input(Shown, InGap, 1420), Pills);

        Assert.Null(c.TakeSwap());
    }

    [Fact]
    public void A_reveal_by_windows_is_not_reported_as_a_swap()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverTray, EdgeY), Pills);

        // Windows has just slid the tray pill up itself.
        var result = c.Update(Input(Shown, OverTray, EdgeY), Pills);

        Assert.Equal(new[] { TrayPill }, result);
        Assert.Null(c.TakeSwap());
    }

    [Fact]
    public void A_swap_that_was_not_collected_is_dropped_when_the_taskbar_hides()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverTray, EdgeY), Pills);

        c.Update(Input(Hidden, 500, 500), Pills);

        Assert.Null(c.TakeSwap());
    }

    [Fact]
    public void Revealed_without_the_mouse_shows_every_pill_and_keeps_them()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, 500, 500), Pills);

        // Win key: the taskbar comes up while the cursor is nowhere near it.
        Assert.Equal(Pills, c.Update(Input(Shown, 500, 500), Pills));
        // Moving onto one pill afterwards does not make the other vanish.
        Assert.Equal(Pills, c.Update(Input(Shown, OverApps, 1420), Pills));
        Assert.Null(c.ShownKind);
    }

    [Fact]
    public void Hiding_again_forgets_which_pill_was_shown()
    {
        var c = new AutoHideController();
        c.Update(Input(Hidden, OverApps, EdgeY), Pills);
        c.Update(Input(Shown, OverApps, EdgeY), Pills);
        c.Update(Input(Hidden, 500, 500), Pills);

        c.Update(Input(Hidden, OverTray, EdgeY), Pills);
        var result = c.Update(Input(Shown, OverTray, EdgeY), Pills);

        Assert.Equal(new[] { TrayPill }, result);
    }

    [Fact]
    public void With_separate_reveal_off_every_pill_comes_up_together()
    {
        var c = new AutoHideController();

        var hidden = c.Update(Input(Hidden, OverApps, EdgeY, separate: false), Pills);
        var shown = c.Update(Input(Shown, OverApps, EdgeY, separate: false), Pills);

        Assert.Equal(new[] { AppsPill, AppsStrip, TrayPill, TrayStrip }, hidden);
        Assert.Equal(Pills, shown);
    }

    [Fact]
    public void Strips_scale_with_dpi()
    {
        var c = new AutoHideController();
        var monitor = new RectI(0, 0, 3840, 2160);
        var hidden = new RectI(0, 2157, 3840, 2229); // 150 %: 72 px tall, 3 px on screen
        var pill = new Pill(SegmentKind.Apps, new RectI(1000, 5, 2000, 67), 24);

        var result = c.Update(new AutoHideInput(true, true, hidden, monitor, 100, 100, 1.5), new[] { pill });

        Assert.Equal(new Pill(SegmentKind.Apps, new RectI(1024, 0, 1976, 6), 0), result[1]);
    }
}
