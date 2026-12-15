using System.Text.Json;
using Win11Docker.Notifications;
using Win11Docker.Settings;
using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class NotificationPlacementTests
{
    // A 3440x1440 screen with a 48 px taskbar along the bottom.
    private static readonly RectI Work = new(0, 0, 3440, 1392);
    // Where Windows puts a 380x340 pop-up: 12 px in from the right, 12 px above the taskbar.
    private static readonly RectI Home = new(3048, 1040, 3428, 1380);

    [Fact]
    public void Gap_is_measured_from_the_bottom_right_corner()
    {
        Assert.Equal((12, 12), NotificationPlacement.GapFromHome(Home, Work, 96));
    }

    [Fact]
    public void A_window_somewhere_else_gives_no_gap()
    {
        Assert.Null(NotificationPlacement.GapFromHome(Home.Offset(-3000, -1000), Work, 96));
        Assert.Null(NotificationPlacement.GapFromHome(Home.Offset(20, 0), Work, 96)); // past the edge
    }

    [Fact]
    public void A_window_moved_up_to_grow_gives_no_gap()
    {
        // Another notification joins: Windows moves the window up by the new card's height before
        // making it taller, so for a moment it sits 169 px above its corner.
        Assert.Null(NotificationPlacement.GapFromHome(Home.Offset(0, -169), Work, 96));
        Assert.Equal((12, 40), NotificationPlacement.GapFromHome(Home.Offset(0, -28), Work, 96));
    }

    [Theory]
    [InlineData(NotificationCorner.TopLeft, 12, 12)]
    [InlineData(NotificationCorner.TopRight, 3048, 12)]
    [InlineData(NotificationCorner.BottomLeft, 12, 1040)]
    [InlineData(NotificationCorner.BottomRight, 3048, 1040)]
    [InlineData(NotificationCorner.TopCenter, 1530, 12)] // (3440 - 380) / 2
    public void Corners_keep_the_same_gap(NotificationCorner corner, int x, int y)
    {
        Assert.Equal((x, y), NotificationPlacement.Target(Home, Work, (12, 12), corner));
    }

    [Fact]
    public void Work_area_offsets_are_respected()
    {
        // A taskbar along the top, on a second monitor to the left.
        var work = new RectI(-1920, 48, 0, 1080);
        var window = new RectI(0, 0, 380, 200);
        Assert.Equal((-1908, 60), NotificationPlacement.Target(window, work, (12, 12), NotificationCorner.TopLeft));
        Assert.Equal((-392, 868), NotificationPlacement.Target(window, work, (12, 12), NotificationCorner.BottomRight));
        Assert.Equal((-1150, 60), NotificationPlacement.Target(window, work, (12, 12), NotificationCorner.TopCenter));
    }

    [Theory]
    [InlineData(NotificationCorner.TopLeft, 12, -2)]
    [InlineData(NotificationCorner.TopCenter, 1530, -2)]
    [InlineData(NotificationCorner.TopRight, 3048, -2)]
    [InlineData(NotificationCorner.BottomLeft, 12, 1040)] // the bottom ones are not raised
    [InlineData(NotificationCorner.BottomRight, 3048, 1040)]
    public void Top_positions_are_raised_by_the_lift(NotificationCorner corner, int x, int y) =>
        Assert.Equal((x, y), NotificationPlacement.Target(Home, Work, (12, 12), corner, topLift: 14));

    [Fact]
    public void The_lift_closes_the_extra_room_above_the_first_card()
    {
        // At 100 % Windows leaves 30 px above the first card and 16 px beside it.
        Assert.Equal(30 - 16, NotificationPlacement.TopLift(96));
        Assert.Equal(21, NotificationPlacement.TopLift(144));
    }

    [Theory]
    [InlineData(NotificationCorner.TopLeft, SlideEdge.Left)]
    [InlineData(NotificationCorner.BottomLeft, SlideEdge.Left)]
    [InlineData(NotificationCorner.TopCenter, SlideEdge.Top)]
    [InlineData(NotificationCorner.TopRight, SlideEdge.None)]
    [InlineData(NotificationCorner.BottomRight, SlideEdge.None)]
    public void Each_position_slides_through_its_own_edge(NotificationCorner corner, SlideEdge edge) =>
        Assert.Equal(edge, NotificationPlacement.SlideEdgeFor(corner));

    [Fact]
    public void The_slide_starts_off_screen_ends_on_target_and_eases_out()
    {
        Assert.Equal(-396, NotificationPlacement.SlidePosition(-396, 0, 0));
        Assert.Equal(0, NotificationPlacement.SlidePosition(-396, 0, 1));
        Assert.Equal(0, NotificationPlacement.SlidePosition(-396, 0, 1.5)); // overshooting time stays put
        int half = NotificationPlacement.SlidePosition(-396, 0, 0.5);
        Assert.True(half > -198, "more than half way at half time (ease-out)");
        Assert.True(half < 0);
    }

    [Fact]
    public void Dropping_down_from_the_top_edge_ends_below_it() =>
        Assert.Equal(12, NotificationPlacement.SlidePosition(-200, 12, 1));

    [Fact]
    public void Default_gap_scales_with_dpi() =>
        Assert.Equal((18, 18), NotificationPlacement.DefaultGap(144));

    [Fact]
    public void Notification_settings_default_to_top_left_with_the_chime()
    {
        var s = new AppSettings();
        Assert.Equal(NotificationCorner.TopLeft, s.NotificationCorner);
        Assert.True(s.NotificationSound);
    }

    [Fact]
    public void Notification_settings_survive_saving()
    {
        var s = new AppSettings { NotificationCorner = NotificationCorner.BottomLeft, NotificationSound = false };
        string json = JsonSerializer.Serialize(s);
        Assert.Contains("\"BottomLeft\"", json);
        var back = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal(NotificationCorner.BottomLeft, back.NotificationCorner);
        Assert.False(back.NotificationSound);

        var centre = JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(new AppSettings { NotificationCorner = NotificationCorner.TopCenter }))!;
        Assert.Equal(NotificationCorner.TopCenter, centre.NotificationCorner);
    }
}
