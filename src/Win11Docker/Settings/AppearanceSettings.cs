using System.Text.Json.Serialization;

namespace Win11Docker.Settings;

/// <summary>How the taskbar's background is drawn.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TaskbarFill
{
    /// <summary>Windows' own look (Win11 Docker leaves the background alone).</summary>
    Normal,
    /// <summary>A solid colour.</summary>
    Opaque,
    /// <summary>A colour with adjustable see-through; fully see-through by default.</summary>
    Clear,
    /// <summary>Frosted glass: the blurred wallpaper behind the taskbar, tinted with the colour.</summary>
    Blur,
}

/// <summary>One taskbar look: background and top line.</summary>
public sealed record TaskbarLook
{
    /// <summary>For the states other than Desktop: use this look in that state (otherwise fall through).</summary>
    public bool Enabled { get; init; }
    public TaskbarFill Fill { get; init; } = TaskbarFill.Normal;
    /// <summary>"#RRGGBB".</summary>
    public string Colour { get; init; } = "#000000";
    /// <summary>For Clear: 0 = fully see-through, 100 = solid. For Blur: how strongly the colour tints the blur.</summary>
    public int Opacity { get; init; }
    /// <summary>For Blur: 0 = slight, 100 = very soft.</summary>
    public int BlurStrength { get; init; } = 50;
    /// <summary>The thin line along the top edge of the taskbar.</summary>
    public bool ShowLine { get; init; } = true;

    /// <summary>True when this look changes nothing about Windows' own taskbar.</summary>
    [JsonIgnore]
    public bool IsWindowsDefault => Fill == TaskbarFill.Normal && ShowLine;

    /// <summary>The colour to draw, as 0xAARRGGBB (opacity already applied).</summary>
    public uint Argb()
    {
        uint rgb = ParseRgb(Colour);
        int alpha = Fill switch
        {
            TaskbarFill.Opaque => 255,
            TaskbarFill.Clear or TaskbarFill.Blur => (Math.Clamp(Opacity, 0, 100) * 255 + 50) / 100, // rounded, in whole numbers
            _ => 0,
        };
        return ((uint)alpha << 24) | rgb;
    }

    public static uint ParseRgb(string? colour)
    {
        if (colour is { Length: 7 } && colour[0] == '#'
            && uint.TryParse(colour.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            return rgb & 0xFFFFFF;
        return 0;
    }

    public TaskbarLook Sanitised() => this with
    {
        Opacity = Math.Clamp(Opacity, 0, 100),
        BlurStrength = Math.Clamp(BlurStrength, 0, 100),
        Colour = $"#{ParseRgb(Colour):X6}",
    };
}

/// <summary>
/// The taskbar's look per situation. The first enabled one in this order wins:
/// Task View open, Search open, Start open, a maximised window, any open window, then Desktop.
/// </summary>
public sealed record AppearanceSettings
{
    public TaskbarLook Desktop { get; init; } = new() { Enabled = true };
    public TaskbarLook VisibleWindow { get; init; } = new();
    public TaskbarLook MaximisedWindow { get; init; } = new();
    public TaskbarLook StartOpen { get; init; } = new();
    public TaskbarLook SearchOpen { get; init; } = new();
    public TaskbarLook TaskViewOpen { get; init; } = new();

    /// <summary>Show every icon on the taskbar and in the tray in black and white (in every state).</summary>
    public bool MonochromeIcons { get; init; }

    /// <summary>True when nothing at all is changed from Windows' own taskbar.</summary>
    [JsonIgnore]
    public bool NothingChanged => AllWindowsDefault && !MonochromeIcons;

    /// <summary>True when no state asks for anything other than Windows' own look.</summary>
    [JsonIgnore]
    public bool AllWindowsDefault =>
        Desktop.IsWindowsDefault
        && (!VisibleWindow.Enabled || VisibleWindow.IsWindowsDefault)
        && (!MaximisedWindow.Enabled || MaximisedWindow.IsWindowsDefault)
        && (!StartOpen.Enabled || StartOpen.IsWindowsDefault)
        && (!SearchOpen.Enabled || SearchOpen.IsWindowsDefault)
        && (!TaskViewOpen.Enabled || TaskViewOpen.IsWindowsDefault);

    public AppearanceSettings Sanitised() => this with
    {
        Desktop = (Desktop ?? new TaskbarLook()).Sanitised() with { Enabled = true },
        VisibleWindow = (VisibleWindow ?? new TaskbarLook()).Sanitised(),
        MaximisedWindow = (MaximisedWindow ?? new TaskbarLook()).Sanitised(),
        StartOpen = (StartOpen ?? new TaskbarLook()).Sanitised(),
        SearchOpen = (SearchOpen ?? new TaskbarLook()).Sanitised(),
        TaskViewOpen = (TaskViewOpen ?? new TaskbarLook()).Sanitised(),
    };
}
