using Microsoft.Win32;

namespace Win11Docker.Notifications;

/// <summary>
/// Gives notifications Win11 Docker's chime. Windows' notification sounds are played by a
/// sandboxed shell process that cannot read sound files outside Windows' own folders, so instead
/// of pointing them at the chime this silences them in the user's sound scheme (keeping the
/// previous sounds to put back) and <see cref="NotificationMover"/> plays the chime itself each
/// time a notification pops up.
/// </summary>
internal static class NotificationSound
{
    /// <summary>The non-repeating notification sounds apps ask for (alarms and calls loop, so they keep theirs).</summary>
    private static readonly string[] Events =
        { "Notification.Default", "Notification.IM", "Notification.Mail", "Notification.SMS", "Notification.Reminder" };

    private const string SchemeKey = @"AppEvents\Schemes\Apps\.Default\";
    private const string BackupKey = @"Software\Win11Docker\NotificationSounds";
    private const string ResourceName = "Win11Docker.notification.wav";

    /// <summary>Where an earlier build wrote the chime for Windows to play.</summary>
    private static string OldFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Win11Docker", "notification.wav");

    private static bool? _applied;
    private static System.Media.SoundPlayer? _player;

    public static void Update(bool on)
    {
        if (_applied == on) return;
        if (on) SilenceWindows();
        else Restore();
        _applied = on;
    }

    /// <summary>Plays the chime (asynchronously). Safe to call from the UI thread at any time.</summary>
    public static void Play()
    {
        try
        {
            if (_player is null)
            {
                var stream = typeof(NotificationSound).Assembly.GetManifestResourceStream(ResourceName);
                if (stream is null) return;
                _player = new System.Media.SoundPlayer(stream);
                _player.Load();
            }
            _player.Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            Log.Write("chime could not be played: " + ex.Message);
        }
    }

    private static void SilenceWindows()
    {
        try
        {
            using var backup = Registry.CurrentUser.CreateSubKey(BackupKey);
            foreach (string ev in Events)
            {
                using var key = Registry.CurrentUser.CreateSubKey(SchemeKey + ev + @"\.Current");
                if (backup.GetValue(ev) is null)
                    backup.SetValue(ev, Raw(key), RegistryValueKind.String);
                if (Raw(key).Length > 0) key.SetValue("", "", RegistryValueKind.String);
            }
            Log.Write("notification sound: Windows' sounds silenced, Win11 Docker plays its chime");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write("notification sound could not be changed: " + ex.Message);
        }
    }

    /// <summary>Puts back the sounds that were set before. Safe to call at any time, from any process.</summary>
    public static void Restore()
    {
        try
        {
            using var backup = Registry.CurrentUser.OpenSubKey(BackupKey);
            if (backup is null) return;
            foreach (string ev in Events)
            {
                if (backup.GetValue(ev, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string previous) continue;
                using var key = Registry.CurrentUser.OpenSubKey(SchemeKey + ev + @"\.Current", writable: true);
                if (key is null) continue;
                string current = Raw(key);
                // Only undo what this app did; a sound the user picked meanwhile stays.
                if (current.Length > 0 && !string.Equals(Environment.ExpandEnvironmentVariables(current), OldFilePath, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsOldChime(previous)) previous = WindowsDefault(ev);
                key.SetValue("", previous, previous.Contains('%') ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            }
            backup.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(BackupKey, throwOnMissingSubKey: false);
            Log.Write("notification sound: Windows' sounds put back");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write("notification sound could not be put back: " + ex.Message);
        }
        finally
        {
            _applied = false;
        }
    }

    private static bool IsOldChime(string path) =>
        string.Equals(Environment.ExpandEnvironmentVariables(path), OldFilePath, StringComparison.OrdinalIgnoreCase);

    private static string WindowsDefault(string ev)
    {
        using var key = Registry.CurrentUser.OpenSubKey(SchemeKey + ev + @"\.Default");
        return key is null ? "" : Raw(key);
    }

    private static string Raw(RegistryKey key) =>
        key.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
}
