using System.Text.Json;
using Win11Docker.Settings;
using Win11Docker.UI;

namespace Win11Docker.Tests;

public class WindowThemeSettingsTests
{
    [Fact]
    public void The_settings_window_defaults_to_dark_with_rounded_corners()
    {
        var s = new AppSettings();
        Assert.Equal(WindowTheme.Dark, s.SettingsTheme);
        Assert.True(s.SettingsRoundedCorners);
    }

    [Fact]
    public void Theme_and_corners_survive_saving_by_name()
    {
        var s = new AppSettings { SettingsTheme = WindowTheme.Cafe, SettingsRoundedCorners = false };
        string json = JsonSerializer.Serialize(s);
        Assert.Contains("\"Cafe\"", json);
        var back = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal(WindowTheme.Cafe, back.SettingsTheme);
        Assert.False(back.SettingsRoundedCorners);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(256)]
    public void The_icon_is_drawn_in_each_theme_s_colours(int size)
    {
        using var dark = IconArt.Draw(size, WindowTheme.Dark);
        using var cafe = IconArt.Draw(size, WindowTheme.Cafe);
        // The middle of the tile: ink for Dark, cream for Cafe.
        var d = dark.GetPixel(size / 2, size / 4);
        var c = cafe.GetPixel(size / 2, size / 4);
        Assert.True(d.GetBrightness() < 0.25f, $"dark tile {d}");
        Assert.True(c.GetBrightness() > 0.8f, $"cafe tile {c}");
        Assert.Equal(0, dark.GetPixel(0, 0).A); // rounded corners stay see-through
    }

    [Fact]
    public void Settings_saved_before_themes_existed_get_the_defaults()
    {
        var back = JsonSerializer.Deserialize<AppSettings>("{\"CornerRadius\": 7}")!;
        Assert.Equal(WindowTheme.Dark, back.SettingsTheme);
        Assert.True(back.SettingsRoundedCorners);
    }
}
