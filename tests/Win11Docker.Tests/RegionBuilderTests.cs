using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class RegionBuilderTests
{
    private static readonly ShapeSettings Defaults = new();

    // The layout measured on the development PC: 3440x48 taskbar, centred icons, tray at the right.
    private static readonly Segment[] Centred =
    {
        new(SegmentKind.Apps, 1302, 2139),
        new(SegmentKind.Tray, 3166, 3440),
    };

    [Fact]
    public void Centred_layout_gives_apps_pill_and_tray_pill()
    {
        var pills = RegionBuilder.Build(3440, 48, Centred, Defaults, 1.0);

        Assert.Equal(2, pills.Count);
        Assert.Equal(new Pill(SegmentKind.Apps, new RectI(1296, 3, 2145, 45), 16), pills[0]);
        // Tray reaches the screen edge, so its right side is held back by the edge margin.
        Assert.Equal(new Pill(SegmentKind.Tray, new RectI(3160, 3, 3437, 45), 16), pills[1]);
    }

    [Fact]
    public void Left_aligned_layout_respects_the_edge_margin()
    {
        var segments = new[] { new Segment(SegmentKind.Apps, 0, 500), new Segment(SegmentKind.Tray, 1700, 1920) };

        var pills = RegionBuilder.Build(1920, 48, segments, Defaults, 1.0);

        Assert.Equal(new RectI(3, 3, 506, 45), pills[0].Rect);
        Assert.Equal(new RectI(1694, 3, 1917, 45), pills[1].Rect);
    }

    [Fact]
    public void Sizes_scale_with_dpi()
    {
        // 150 %: 72 px tall taskbar, settings are logical pixels.
        var segments = new[] { new Segment(SegmentKind.Apps, 1000, 2000) };

        var pills = RegionBuilder.Build(3840, 72, segments, Defaults, 1.5);

        var pill = Assert.Single(pills);
        Assert.Equal(new RectI(1000 - 9, 5, 2000 + 9, 72 - 5), pill.Rect); // 6*1.5 = 9, 3*1.5 = 4.5 -> 5
        Assert.Equal(24, pill.Radius);
    }

    [Fact]
    public void Radius_never_exceeds_half_the_pill()
    {
        var segments = new[] { new Segment(SegmentKind.Apps, 100, 600) };

        var pill = Assert.Single(RegionBuilder.Build(1920, 48, segments, Defaults with { CornerRadius = 40 }, 1.0));

        Assert.Equal(21, pill.Radius); // pill is 42 px tall
    }

    [Fact]
    public void Pills_that_nearly_touch_are_merged()
    {
        // Taskbar almost full: the icons end 10 px before the tray starts.
        var segments = new[] { new Segment(SegmentKind.Apps, 200, 1690), new Segment(SegmentKind.Tray, 1700, 1920) };

        var pill = Assert.Single(RegionBuilder.Build(1920, 48, segments, Defaults, 1.0));

        Assert.Equal(SegmentKind.Apps, pill.Kind);
        Assert.Equal(new RectI(194, 3, 1917, 45), pill.Rect);
    }

    [Fact]
    public void Joined_mode_spans_from_first_to_last_segment()
    {
        var pill = Assert.Single(RegionBuilder.Build(3440, 48, Centred, Defaults with { SeparateTray = false }, 1.0));

        Assert.Equal(new RectI(1296, 3, 3437, 45), pill.Rect);
    }

    [Fact]
    public void A_far_left_widgets_button_gets_its_own_pill()
    {
        var segments = new[]
        {
            new Segment(SegmentKind.Other, 0, 150),
            new Segment(SegmentKind.Apps, 1302, 2139),
            new Segment(SegmentKind.Tray, 3166, 3440),
        };

        var pills = RegionBuilder.Build(3440, 48, segments, Defaults, 1.0);

        Assert.Equal(3, pills.Count);
        Assert.Equal(SegmentKind.Other, pills[0].Kind);
        Assert.Equal(new RectI(3, 3, 156, 45), pills[0].Rect);
    }

    [Fact]
    public void Margins_larger_than_the_taskbar_are_ignored()
    {
        var segments = new[] { new Segment(SegmentKind.Apps, 100, 600) };

        var pill = Assert.Single(RegionBuilder.Build(1920, 48, segments,
            Defaults with { MarginTop = 30, MarginBottom = 30 }, 1.0));

        Assert.Equal(0, pill.Rect.Top);
        Assert.Equal(48, pill.Rect.Bottom);
    }

    [Fact]
    public void Nothing_measured_gives_no_pills()
    {
        Assert.Empty(RegionBuilder.Build(1920, 48, Array.Empty<Segment>(), Defaults, 1.0));
        Assert.Empty(RegionBuilder.Build(0, 48, Centred, Defaults, 1.0));
    }

    [Fact]
    public void Full_bar_is_one_square_piece()
    {
        var pill = Assert.Single(RegionBuilder.FullBar(1920, 48));

        Assert.Equal(new RectI(0, 0, 1920, 48), pill.Rect);
        Assert.Equal(0, pill.Radius);
    }
}
