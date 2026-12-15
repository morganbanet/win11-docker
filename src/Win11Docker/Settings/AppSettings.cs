using System.Text.Json;
using System.Text.Json.Serialization;
using Win11Docker.Notifications;
using Win11Docker.Taskbar;

namespace Win11Docker.Settings;

/// <summary>User settings, stored as JSON in %AppData%\Win11Docker\settings.json. Sizes are logical pixels.</summary>
public sealed record AppSettings
{
    public bool Enabled { get; init; } = true;
    public int CornerRadius { get; init; } = 16;
    public int MarginTop { get; init; } = 3;
    public int MarginBottom { get; init; } = 3;
    public int PaddingX { get; init; } = 6;
    public int EdgeMargin { get; init; } = 3;
    public bool SeparateTray { get; init; } = true;
    /// <summary>With Windows' taskbar auto-hide on: hovering a pill's edge reveals only that pill.</summary>
    public bool SeparateReveal { get; init; } = true;
    public bool FillOnMaximise { get; init; }
    /// <summary>The tray pill is hidden until the pointer is over it (taskbar not auto-hidden).</summary>
    public bool HideTrayUntilHover { get; init; }

    /// <summary>Which corner of the screen Windows' notification pop-ups appear in.</summary>
    public NotificationCorner NotificationCorner { get; init; } = NotificationCorner.TopLeft;
    /// <summary>Notifications play Win11 Docker's chime instead of Windows' sound.</summary>
    public bool NotificationSound { get; init; } = true;
    /// <summary>Notification pop-ups get square corners instead of Windows' rounded ones.</summary>
    public bool NotificationSquareCorners { get; init; }

    /// <summary>The look of the settings window itself.</summary>
    public UI.WindowTheme SettingsTheme { get; init; } = UI.WindowTheme.Dark;
    /// <summary>Rounded corners on the settings window and everything in it (off: all square).</summary>
    public bool SettingsRoundedCorners { get; init; } = true;

    /// <summary>Background colour / transparency of the taskbar, per situation.</summary>
    public AppearanceSettings Appearance { get; init; } = new();

    [JsonIgnore]
    public ShapeSettings Shape => new()
    {
        CornerRadius = CornerRadius,
        MarginTop = MarginTop,
        MarginBottom = MarginBottom,
        PaddingX = PaddingX,
        EdgeMargin = EdgeMargin,
        SeparateTray = SeparateTray,
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Win11Docker", "settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Where settings were kept before the app was renamed; read once if nothing newer exists.</summary>
    private static string LegacyFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DockTB", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            string path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
            if (File.Exists(path))
                return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new()).Sanitised();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write("settings could not be read, using defaults: " + ex.Message);
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, FilePath, overwrite: true); // atomic replace
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("settings could not be saved: " + ex.Message);
        }
    }

    private AppSettings Sanitised() => this with
    {
        CornerRadius = Math.Clamp(CornerRadius, 0, 40),
        MarginTop = Math.Clamp(MarginTop, 0, 20),
        MarginBottom = Math.Clamp(MarginBottom, 0, 20),
        PaddingX = Math.Clamp(PaddingX, 0, 60),
        EdgeMargin = Math.Clamp(EdgeMargin, 0, 60),
        Appearance = (Appearance ?? new AppearanceSettings()).Sanitised(),
        NotificationCorner = Enum.IsDefined(NotificationCorner) ? NotificationCorner : NotificationCorner.TopLeft,
        SettingsTheme = Enum.IsDefined(SettingsTheme) ? SettingsTheme : UI.WindowTheme.Dark,
    };
}
