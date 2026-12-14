using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class TrayPeekTests
{
    [Fact]
    public void Hidden_until_the_pointer_arrives()
    {
        var p = new TrayPeek();

        Assert.False(p.Update(hovered: false, keepOpen: false, now: 0));
        Assert.True(p.Update(hovered: true, keepOpen: false, now: 100));
    }

    [Fact]
    public void Stays_a_moment_after_the_pointer_leaves_then_goes()
    {
        var p = new TrayPeek { HideDelayMs = 700 };
        p.Update(true, false, 1000);

        Assert.True(p.Update(false, false, 1500));
        Assert.True(p.Update(false, false, 1699));
        Assert.False(p.Update(false, false, 1700));
    }

    [Fact]
    public void Coming_back_within_the_delay_keeps_it()
    {
        var p = new TrayPeek { HideDelayMs = 700 };
        p.Update(true, false, 1000);
        p.Update(false, false, 1500);

        p.Update(true, false, 1600);

        Assert.True(p.Update(false, false, 2200));  // 600 ms after the last hover
        Assert.False(p.Update(false, false, 2300));
    }

    [Fact]
    public void An_open_tray_menu_or_panel_keeps_it_up()
    {
        var p = new TrayPeek { HideDelayMs = 700 };
        p.Update(true, false, 0);

        Assert.True(p.Update(false, keepOpen: true, now: 5000));
        Assert.True(p.Update(false, false, 5600));
        Assert.False(p.Update(false, false, 5700));
    }

    [Fact]
    public void An_open_tray_panel_alone_brings_it_up()
    {
        var p = new TrayPeek();

        Assert.True(p.Update(false, keepOpen: true, now: 0)); // e.g. opened with Win+N
    }
}
