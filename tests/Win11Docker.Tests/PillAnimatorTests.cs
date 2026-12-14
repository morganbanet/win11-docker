using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class PillAnimatorTests
{
    private static Pill Apps(int left, int right, int radius = 16) =>
        new(SegmentKind.Apps, new RectI(left, 3, right, 45), radius);

    private static Pill Tray(int left, int right, int radius = 16) =>
        new(SegmentKind.Tray, new RectI(left, 3, right, 45), radius);

    private static PillAnimator NewAnimator() =>
        new() { GrowMs = 200, ShrinkMs = 300, ShrinkDelayMs = 60, ShrinkMinHoldMs = 0, MoveMinMs = 250, MoveMaxMs = 450 };

    [Fact]
    public void Closing_an_app_keeps_the_pill_wide_until_the_icons_have_really_moved()
    {
        // What the real taskbar reported when an app was closed: the final left edge at once
        // (icons not yet moved on screen), then ~550 ms later the icons sliding from the old
        // place to the new one.
        var a = new PillAnimator(); // real defaults
        a.Update(new[] { Apps(1211, 2230) }, 0);

        int Left(int target, long t) => a.Update(new[] { Apps(target, 2208) }, t)[0].Rect.Left;

        for (long t = 1000; t < 1550; t += 16) Assert.Equal(1211, Left(1233, t)); // the early, final reading
        int previous = 1211;
        int step = 0;
        for (long t = 1550; t < 1750; t += 16, step++)
        {
            int l = Left(Math.Min(1233, 1211 + step * 2), t);   // icons sliding
            Assert.True(l <= 1211 + step * 2, $"pill edge {l} ahead of the sliding icons at {t}");
            Assert.True(l >= previous, "pill edge went back out");
            previous = l;
        }
        Assert.Equal(1233, Left(1233, 2600));
    }

    [Fact]
    public void A_settled_change_shrinks_without_waiting()
    {
        var a = new PillAnimator(); // real defaults, including the long hold
        var full = new RectI(0, 0, 3440, 48);
        a.Update(new[] { new Pill(SegmentKind.Apps, full, 0) }, 0);

        // Window restored: the pill goes back from the full bar at once.
        a.Update(new[] { Apps(1211, 2230) }, 1000, settled: true);
        var p = a.Update(new[] { Apps(1211, 2230) }, 1150)[0].Rect;

        Assert.InRange(p.Left, 1, 1210);
        Assert.Equal(Apps(1211, 2230), a.Update(new[] { Apps(1211, 2230) }, 1600)[0]);
    }

    [Fact]
    public void A_small_shift_of_both_edges_is_not_treated_as_the_pill_gliding_across()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 250;
        a.Update(new[] { Apps(1214, 2227) }, 0);

        // While an icon is added the taskbar can briefly report the strip shifted right by an
        // icon: the left edge must wait (inward), only the right edge may move out at once.
        a.Update(new[] { Apps(1235, 2249) }, 1000);
        var p = a.Update(new[] { Apps(1235, 2249) }, 1100)[0].Rect;

        Assert.Equal(1214, p.Left);
        Assert.InRange(p.Right, 2228, 2249);
    }

    [Fact]
    public void A_shrink_that_is_trimmed_while_waiting_still_waits()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 250;
        a.Update(new[] { Apps(1211, 2230) }, 0);

        // Icon removed: told to shrink to 2205, then (still in the pause) to only 2211.
        a.Update(new[] { Apps(1211, 2205) }, 1000);
        a.Update(new[] { Apps(1211, 2211) }, 1050);

        Assert.Equal(2230, a.Update(new[] { Apps(1211, 2211) }, 1150)[0].Rect.Right); // still paused
        Assert.Equal(2211, a.Update(new[] { Apps(1211, 2211) }, 1700)[0].Rect.Right);
    }

    [Fact]
    public void A_brief_smaller_reading_while_growing_never_shows()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 250;
        a.Update(new[] { Apps(1236, 2205) }, 0);

        // Adding an icon, the taskbar reports the final size, then for a while a smaller one,
        // then the final size again (seen on the real taskbar).
        a.Update(new[] { Apps(1214, 2227) }, 1000);
        int widest = 1236; // smallest left edge seen so far = widest the pill has been
        for (long t = 1016; t <= 1500; t += 16)
        {
            var target = t is >= 1050 and < 1250 ? Apps(1235, 2227) : Apps(1214, 2227);
            int left = a.Update(new[] { target }, t)[0].Rect.Left;
            Assert.True(left <= widest, $"pill shrank back to {left} at {t} after reaching {widest}");
            widest = left;
        }
        Assert.Equal(1214, a.Update(new[] { Apps(1214, 2227) }, 1600)[0].Rect.Left);
    }

    [Fact]
    public void Shrinking_waits_until_the_taskbar_has_stopped_moving()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 150;
        a.ShrinkHoldMaxMs = 800;
        a.Update(new[] { Apps(1214, 2227) }, 0);

        // Removing an icon: the taskbar reports the left edge creeping right every frame.
        for (int frame = 1; frame <= 20; frame++)
        {
            int left = a.Update(new[] { Apps(1214 + frame, 2227) }, 1000 + frame * 16)[0].Rect.Left;
            Assert.Equal(1214, left); // icons still sliding: the pill does not close in on them
        }

        // Last change at 1320: 150 ms of stillness, then a 300 ms move.
        Assert.Equal(1214, a.Update(new[] { Apps(1234, 2227) }, 1460)[0].Rect.Left);
        Assert.Equal(1234, a.Update(new[] { Apps(1234, 2227) }, 1800)[0].Rect.Left);
    }

    [Fact]
    public void Every_new_shrink_gets_its_own_pause()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 150;
        a.Update(new[] { Apps(1000, 2000) }, 0);

        a.Update(new[] { Apps(1020, 2000) }, 1000);
        Assert.Equal(1020, a.Update(new[] { Apps(1020, 2000) }, 2000)[0].Rect.Left); // done

        a.Update(new[] { Apps(1040, 2000) }, 5000);
        Assert.Equal(1020, a.Update(new[] { Apps(1040, 2000) }, 5100)[0].Rect.Left); // pausing again
    }

    [Fact]
    public void A_target_that_never_settles_is_followed_after_the_cap()
    {
        var a = NewAnimator();
        a.ShrinkDelayMs = 150;
        a.ShrinkHoldMaxMs = 400;
        a.Update(new[] { Apps(1000, 2000) }, 0);

        int left = 1000;
        for (long t = 1000; t <= 2000; t += 16)
            left = a.Update(new[] { Apps(1000 + (int)((t - 1000) / 16), 2000) }, t)[0].Rect.Left;

        Assert.True(left > 1000, "the pill should have started closing in after the 400 ms cap");
    }

    private static Pill Only(IReadOnlyList<Pill> pills, SegmentKind kind) => pills.Single(p => p.Kind == kind);

    [Fact]
    public void The_first_shape_appears_at_once()
    {
        var a = NewAnimator();

        var result = a.Update(new[] { Apps(100, 500), Tray(900, 1000) }, 0);

        Assert.Equal(new[] { Apps(100, 500), Tray(900, 1000) }, result);
        Assert.False(a.IsAnimating);
    }

    [Fact]
    public void An_unchanged_shape_stays_still()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(100, 500) }, 0);

        var result = a.Update(new[] { Apps(100, 500) }, 16);

        Assert.Equal(new[] { Apps(100, 500) }, result);
        Assert.False(a.IsAnimating);
    }

    [Fact]
    public void A_new_icon_widens_the_pill_gradually_not_in_one_jump()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(100, 500) }, 0);

        // An icon appears at the right end: the right edge goes from 500 to 544.
        var start = a.Update(new[] { Apps(100, 544) }, 1000);
        var mid = a.Update(new[] { Apps(100, 544) }, 1060);
        var end = a.Update(new[] { Apps(100, 544) }, 1200);

        Assert.Equal(500, start[0].Rect.Right);
        Assert.InRange(mid[0].Rect.Right, 501, 543);
        Assert.Equal(544, end[0].Rect.Right);
        Assert.Equal(100, mid[0].Rect.Left);
        Assert.False(a.IsAnimating);
    }

    [Fact]
    public void Growing_starts_immediately_but_shrinking_waits_a_moment()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(100, 500) }, 0);

        a.Update(new[] { Apps(100, 544) }, 1000);
        Assert.True(a.Update(new[] { Apps(100, 544) }, 1030)[0].Rect.Right > 500);

        a.Update(new[] { Apps(100, 544) }, 2000); // settled
        a.Update(new[] { Apps(100, 500) }, 3000);
        Assert.Equal(544, a.Update(new[] { Apps(100, 500) }, 3050)[0].Rect.Right); // still waiting
        Assert.InRange(a.Update(new[] { Apps(100, 500) }, 3200)[0].Rect.Right, 501, 543);
        Assert.Equal(500, a.Update(new[] { Apps(100, 500) }, 3400)[0].Rect.Right);
    }

    [Fact]
    public void A_target_that_keeps_moving_is_followed_without_jumps()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(100, 500) }, 0);

        // The taskbar's own animation reports the right edge creeping outwards every frame.
        int previous = 500;
        for (int frame = 1; frame <= 20; frame++)
        {
            var r = a.Update(new[] { Apps(100, 500 + frame * 3) }, 1000 + frame * 16)[0].Rect.Right;
            Assert.InRange(r, previous, previous + 20); // never backwards, never a big jump
            previous = r;
        }
        Assert.Equal(560, a.Update(new[] { Apps(100, 560) }, 2000)[0].Rect.Right);
    }

    [Fact]
    public void Switching_alignment_glides_the_whole_pill_and_keeps_its_width()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(1300, 2140) }, 0);

        // Centre -> left: the same icons, 1297 px further left.
        var target = new[] { Apps(3, 843) };
        a.Update(target, 1000);
        for (long t = 1016; t < 1450; t += 16)
        {
            var p = a.Update(target, t)[0].Rect;
            Assert.InRange(p.Width, 838, 842); // keeps its width all the way across
            Assert.InRange(p.Left, 3, 1300);
        }
        Assert.Equal(Apps(3, 843), a.Update(target, 1500)[0]);
    }

    [Fact]
    public void Maximising_spreads_the_pills_into_the_full_bar_and_restoring_brings_them_back()
    {
        var a = NewAnimator();
        var pills = new[] { Apps(1300, 2140), Tray(3160, 3437) };
        var full = new RectI(0, 0, 3440, 48);
        var filled = pills.Select(p => p with { Rect = full, Radius = 0 }).ToArray();
        a.Update(pills, 0);

        a.Update(filled, 1000);
        var apps = Only(a.Update(filled, 1080), SegmentKind.Apps);
        Assert.InRange(apps.Rect.Left, 1, 1299);    // on its way out to the left end
        Assert.InRange(apps.Rect.Right, 2141, 3439);
        Assert.InRange(apps.Radius, 0, 15);

        var done = a.Update(filled, 1300);
        Assert.All(done, p => Assert.Equal(full, p.Rect));
        Assert.All(done, p => Assert.Equal(0, p.Radius));

        a.Update(pills, 2000);
        var back = a.Update(pills, 2200);
        Assert.InRange(Only(back, SegmentKind.Apps).Rect.Left, 1, 1299);
        Assert.Equal(pills, a.Update(pills, 2500));
        Assert.False(a.IsAnimating);
    }

    [Fact]
    public void A_pill_that_appears_grows_out_of_its_centre()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(1300, 2140) }, 0);

        var target = new[] { Apps(1300, 2140), Tray(3160, 3440) };
        a.Update(target, 1000);
        var tray = Only(a.Update(target, 1060), SegmentKind.Tray).Rect;

        Assert.True(tray.Width is > 0 and < 280);
        Assert.InRange((tray.Left + tray.Right) / 2, 3295, 3305);
        Assert.Equal(target, a.Update(target, 1400));
    }

    [Fact]
    public void A_pill_that_disappears_shrinks_into_its_centre_then_is_gone()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(1300, 2140), Tray(3160, 3440) }, 0);

        var target = new[] { Apps(1300, 2140) };
        a.Update(target, 1000);
        var tray = Only(a.Update(target, 1150), SegmentKind.Tray).Rect;

        Assert.True(tray.Width is > 0 and < 280);
        Assert.Equal(target, a.Update(target, 1400));
        Assert.False(a.IsAnimating);
    }

    [Fact]
    public void Reset_makes_the_next_shape_appear_at_once()
    {
        var a = NewAnimator();
        a.Update(new[] { Apps(100, 500) }, 0);

        a.Reset();
        var result = a.Update(new[] { Apps(300, 900) }, 10);

        Assert.Equal(new[] { Apps(300, 900) }, result);
        Assert.False(a.IsAnimating);
    }
}
