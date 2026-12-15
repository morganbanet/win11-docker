using System.Text.Json.Serialization;
using W = System.Windows;
using WM = System.Windows.Media;

namespace Win11Docker.UI;

/// <summary>The look of the settings window itself (the taskbar is not affected).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WindowTheme
{
    /// <summary>Deep ink with a blue-to-mint accent, the app icon's colours.</summary>
    Dark,
    /// <summary>Latte and cream.</summary>
    Cafe,
}

/// <summary>
/// Colours and corner sizes for the settings window, put into its resources under fixed keys.
/// The window's styles use them as dynamic resources, so a change applies at once.
/// </summary>
internal static class SettingsTheme
{
    public static readonly WindowTheme[] All = { WindowTheme.Dark, WindowTheme.Cafe };

    public static string Name(WindowTheme theme) => theme == WindowTheme.Cafe ? "Cafe" : "Dark";

    public static string Description(WindowTheme theme) => theme == WindowTheme.Cafe
        ? "Latte and cream, with caramel accents"
        : "Deep ink, with the icon's blue and mint";

    /// <summary>A few colours to show for the theme, "#RRGGBB".</summary>
    public static string[] Swatches(WindowTheme theme) => theme == WindowTheme.Cafe
        ? new[] { "#F5EBDD", "#FBF6EF", "#D2AE88", "#B08968", "#3B2A20" }
        : new[] { "#16181D", "#1B1E24", "#A8D8FF", "#A6EBD3", "#ECEFF4" };

    /// <summary>Whether Windows should draw the window's frame (border, snap previews) dark.</summary>
    public static bool IsDark(WindowTheme theme) => theme != WindowTheme.Cafe;

    /// <summary>The colour of the thin border Windows draws around the window, as "#RRGGBB".</summary>
    public static string Edge(WindowTheme theme) => theme == WindowTheme.Cafe ? "#D9C3A5" : "#2E333C";

    private static readonly Dictionary<string, string> DarkColours = new()
    {
        ["Text"] = "#ECEFF4",
        ["Tile"] = "#1B1E24",
        ["TileEdge"] = "#2A2E36",
        ["Muted"] = "#9AA3B2",
        ["Faint"] = "#667080",
        ["Track"] = "#2C313A",
        ["OnAccent"] = "#14161B",
        ["Hover"] = "#20FFFFFF",
        ["GhostFill"] = "#1FFFFFFF",
        ["GhostHover"] = "#35FFFFFF",
        ["KnobOff"] = "#8E96A4",
        ["KnobOn"] = "#14161B",
        ["Halo"] = "#59A8D8FF",
        ["ThumbDot"] = "#FFFFFF",
        ["ScrollThumb"] = "#3A3F4A",
        ["PreviewBack"] = "#0B0D14",
        ["PreviewEdge"] = "#2E333C",
        ["DotStroke"] = "#40FFFFFF",
        ["DotHover"] = "#60FFFFFF",
        ["DotSelected"] = "#A8D8FF",
        ["Chip"] = "#D014171D",
        ["ScreenFace"] = "#14171D",
        ["Selected"] = "#A8D8FF",
    };

    private static readonly Dictionary<string, string> CafeColours = new()
    {
        ["Text"] = "#3B2A20",
        ["Tile"] = "#FBF6EF",
        ["TileEdge"] = "#E6D5BF",
        ["Muted"] = "#7D6555",
        ["Faint"] = "#A38B77",
        ["Track"] = "#EADCC9",
        ["OnAccent"] = "#FFFFFF",
        ["Hover"] = "#143B2A20",
        ["GhostFill"] = "#123B2A20",
        ["GhostHover"] = "#243B2A20",
        ["KnobOff"] = "#B8A08A",
        ["KnobOn"] = "#FFFFFF",
        ["Halo"] = "#59B08968",
        ["ThumbDot"] = "#FFFFFF",
        ["ScrollThumb"] = "#D9C3A5",
        ["PreviewBack"] = "#EADBC8",
        ["PreviewEdge"] = "#E3CFB5",
        ["DotStroke"] = "#303B2A20",
        ["DotHover"] = "#603B2A20",
        ["DotSelected"] = "#B08968",
        ["Chip"] = "#E8FBF6EF",
        ["ScreenFace"] = "#EADBC8",
        ["Selected"] = "#B08968",
    };

    /// <summary>Corner radii at full roundness; all of them become 0 with rounded corners off.</summary>
    private static readonly Dictionary<string, double> Radii = new()
    {
        ["RadiusTile"] = 14,
        ["RadiusPill"] = 16,
        ["RadiusCapsule"] = 13,
        ["RadiusKnob"] = 9,
        ["RadiusThumb"] = 10,
        ["RadiusThumbDot"] = 7,
        ["RadiusTrack"] = 3,
        ["RadiusPreview"] = 16,
        ["RadiusScreen"] = 12,
        ["RadiusChip"] = 18,
        ["RadiusScroll"] = 4,
        ["RadiusDot"] = 15,
        ["RadiusDotInner"] = 10,
        ["RadiusCard"] = 5,
    };

    public static void Apply(W.ResourceDictionary resources, WindowTheme theme, bool rounded)
    {
        bool cafe = theme == WindowTheme.Cafe;
        foreach (var (key, hex) in cafe ? CafeColours : DarkColours)
            resources[key] = Frozen(new WM.SolidColorBrush(Colour(hex)));

        resources["Accent"] = Frozen(Gradient(cafe ? "#D2AE88" : "#A8D8FF", cafe ? "#B08968" : "#A6EBD3", horizontal: true));
        resources["WindowBack"] = Frozen(Gradient(cafe ? "#F7EFE4" : "#16181D", cafe ? "#EFE2CF" : "#121417", horizontal: false));

        foreach (var (key, radius) in Radii)
            resources[key] = new W.CornerRadius(rounded ? radius : 0);
    }

    public static WM.Color Colour(string hex) => (WM.Color)WM.ColorConverter.ConvertFromString(hex);

    private static WM.LinearGradientBrush Gradient(string from, string to, bool horizontal) =>
        new(Colour(from), Colour(to), new W.Point(0, 0), horizontal ? new W.Point(1, 0) : new W.Point(1, 1));

    private static T Frozen<T>(T brush) where T : W.Freezable
    {
        brush.Freeze();
        return brush;
    }
}
