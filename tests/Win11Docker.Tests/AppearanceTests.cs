using System.Text.Json;
using Win11Docker.Settings;
using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class AppearanceTests
{
    private static readonly TaskbarLook Clear = new() { Enabled = true, Fill = TaskbarFill.Clear, Colour = "#102030", Opacity = 50 };
    private static readonly TaskbarLook Solid = new() { Enabled = true, Fill = TaskbarFill.Opaque, Colour = "#FF0000" };

    private static ScreenFacts Facts(bool visible = false, bool maximised = false, bool start = false,
                                     bool search = false, bool taskView = false) =>
        new(visible, maximised, start, search, taskView);

    [Fact]
    public void By_default_nothing_differs_from_Windows()
    {
        var a = new AppearanceSettings();

        Assert.True(a.AllWindowsDefault);
        Assert.True(AppearanceState.Resolve(a, Facts(visible: true, maximised: true, start: true)).Look.IsWindowsDefault);
    }

    [Fact]
    public void Black_and_white_icons_count_as_a_change_on_their_own()
    {
        var a = new AppearanceSettings { MonochromeIcons = true };

        Assert.True(a.AllWindowsDefault);   // the background is still Windows' own
        Assert.False(a.NothingChanged);     // but the component is needed for the icons
        Assert.True(new AppearanceSettings().NothingChanged);
    }

    [Fact]
    public void Black_and_white_icons_survive_saving()
    {
        var a = new AppearanceSettings { MonochromeIcons = true }.Sanitised();

        var back = JsonSerializer.Deserialize<AppearanceSettings>(JsonSerializer.Serialize(a))!;

        Assert.True(back.MonochromeIcons);
    }

    [Fact]
    public void The_desktop_look_applies_when_nothing_else_does()
    {
        var a = new AppearanceSettings { Desktop = Clear };

        var (situation, look) = AppearanceState.Resolve(a, Facts(visible: true));

        Assert.Equal(TaskbarSituation.Desktop, situation);
        Assert.Equal(Clear, look);
        Assert.False(a.AllWindowsDefault);
    }

    [Fact]
    public void A_situation_only_counts_when_its_look_is_enabled()
    {
        var a = new AppearanceSettings { Desktop = Clear, MaximisedWindow = Solid with { Enabled = false } };

        Assert.Equal(TaskbarSituation.Desktop, AppearanceState.Resolve(a, Facts(visible: true, maximised: true)).Situation);
    }

    [Fact]
    public void Task_View_beats_Search_beats_Start_beats_maximised_beats_visible()
    {
        var a = new AppearanceSettings
        {
            Desktop = Clear,
            VisibleWindow = Solid with { Colour = "#000001" },
            MaximisedWindow = Solid with { Colour = "#000002" },
            StartOpen = Solid with { Colour = "#000003" },
            SearchOpen = Solid with { Colour = "#000004" },
            TaskViewOpen = Solid with { Colour = "#000005" },
        };

        Assert.Equal(TaskbarSituation.TaskViewOpen, AppearanceState.Resolve(a, Facts(true, true, true, true, true)).Situation);
        Assert.Equal(TaskbarSituation.SearchOpen, AppearanceState.Resolve(a, Facts(true, true, true, true, false)).Situation);
        Assert.Equal(TaskbarSituation.StartOpen, AppearanceState.Resolve(a, Facts(true, true, true, false, false)).Situation);
        Assert.Equal(TaskbarSituation.MaximisedWindow, AppearanceState.Resolve(a, Facts(true, true)).Situation);
        Assert.Equal(TaskbarSituation.VisibleWindow, AppearanceState.Resolve(a, Facts(true)).Situation);
        Assert.Equal(TaskbarSituation.Desktop, AppearanceState.Resolve(a, Facts()).Situation);
    }

    [Theory]
    [InlineData(TaskbarFill.Opaque, 10, 0xFF102030u)]  // opaque ignores the opacity slider
    [InlineData(TaskbarFill.Clear, 0, 0x00102030u)]    // fully see-through
    [InlineData(TaskbarFill.Clear, 50, 0x80102030u)]
    [InlineData(TaskbarFill.Clear, 100, 0xFF102030u)]
    public void Colour_and_opacity_become_one_argb_value(TaskbarFill fill, int opacity, uint expected)
    {
        var look = new TaskbarLook { Fill = fill, Colour = "#102030", Opacity = opacity };

        Assert.Equal(expected, look.Argb());
    }

    [Fact]
    public void Hiding_the_line_alone_is_not_the_Windows_default()
    {
        Assert.False(new TaskbarLook { ShowLine = false }.IsWindowsDefault);
        Assert.True(new TaskbarLook().IsWindowsDefault);
    }

    [Fact]
    public void Bad_values_from_the_settings_file_are_repaired()
    {
        var look = new TaskbarLook { Colour = "red", Opacity = 250 }.Sanitised();

        Assert.Equal("#000000", look.Colour);
        Assert.Equal(100, look.Opacity);
    }

    [Fact]
    public void Appearance_settings_survive_a_save_and_load_round_trip()
    {
        var a = new AppearanceSettings { Desktop = Clear, StartOpen = Solid };

        string json = JsonSerializer.Serialize(a);
        var back = JsonSerializer.Deserialize<AppearanceSettings>(json)!.Sanitised();

        Assert.Equal(a.Desktop, back.Desktop);
        Assert.Equal(a.StartOpen, back.StartOpen);
        Assert.Contains("\"Clear\"", json); // stored by name, readable in the file
    }
}
