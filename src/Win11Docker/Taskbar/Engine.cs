using System.Diagnostics;
using Win11Docker.Settings;

namespace Win11Docker.Taskbar;

/// <summary>
/// The single background thread that owns all UI Automation and window-region calls. It ticks
/// slowly when nothing happens and quickly for a short burst after any change.
/// </summary>
internal sealed class Engine
{
    private const int IdleTickMs = 100;
    // With auto-hide on, the pill to reveal must be chosen before Windows starts the slide, so
    // the cursor is watched at frame rate (a tick is just a few cheap in-process calls).
    private const int AutoHideIdleTickMs = 16;
    private const int FastTickMs = 16;
    private const int BurstMs = 600;

    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private volatile bool _stop;
    private volatile AppSettings _settings;
    private int _settingsVersion;
    private int _layoutHint;
    private int _motionHint;
    private int _relocate;
    private int _alignmentHint = -1; // -1 none, 0 left, 1 centre

    public Engine(AppSettings settings) => _settings = settings;

    /// <summary>The icon alignment setting changed: the icons are about to fly across.</summary>
    public void NotifyAlignmentChanged(bool centred)
    {
        Interlocked.Exchange(ref _alignmentHint, centred ? 1 : 0);
        NotifyLayoutMayHaveChanged();
    }

    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        Interlocked.Increment(ref _settingsVersion);
        NotifyLayoutMayHaveChanged();
    }

    /// <summary>A window opened/closed/activated, or similar: re-measure soon.</summary>
    public void NotifyLayoutMayHaveChanged()
    {
        Interlocked.Exchange(ref _layoutHint, 1);
        _wake.Set();
    }

    /// <summary>The taskbar window moved (auto-hide slide): tick fast, no re-measure needed.</summary>
    public void NotifyTaskbarMoved()
    {
        Interlocked.Exchange(ref _motionHint, 1);
        _wake.Set();
    }

    /// <summary>Explorer restarted or the display setup changed: look for the taskbars again.</summary>
    public void NotifyTaskbarsMayHaveChanged()
    {
        Interlocked.Exchange(ref _relocate, 1);
        NotifyLayoutMayHaveChanged();
    }

    public void Start()
    {
        if (_thread is not null) return;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "Win11Docker.Engine" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>
    /// Stops the loop; the worker restores every taskbar before it ends, so nothing can re-clip
    /// afterwards. If the worker is stuck (explorer hung), fall back to a blunt reset.
    /// </summary>
    public void Stop()
    {
        var thread = _thread;
        if (thread is null) return;
        _stop = true;
        _wake.Set();
        if (!thread.Join(3000))
        {
            Log.Write("engine did not stop in time; resetting taskbars directly");
            TaskbarShaper.ResetAll();
            AppearanceClient.RestoreAll();
        }
        _thread = null;
    }

    private void Run()
    {
        var sessions = new Dictionary<nint, TaskbarSession>();
        var clock = Stopwatch.StartNew();
        long nextLocate = 0;
        long burstUntil = 0;
        long nextAppearance = 0;
        var appearance = new AppearanceClient();
        var screen = new ScreenWatcher();
        var blur = new WallpaperBlur();

        try
        {
            while (!_stop)
            {
                long now = clock.ElapsedMilliseconds;
                bool layoutHint = Interlocked.Exchange(ref _layoutHint, 0) != 0;
                bool motionHint = Interlocked.Exchange(ref _motionHint, 0) != 0;
                bool relocate = Interlocked.Exchange(ref _relocate, 0) != 0;
                int alignment = Interlocked.Exchange(ref _alignmentHint, -1);
                if (alignment >= 0)
                {
                    foreach (var session in sessions.Values) session.ExpectAlignment(alignment == 1, now);
                }
                if (layoutHint || motionHint) burstUntil = now + BurstMs;

                if (relocate || now >= nextLocate || sessions.Values.Any(s => s.Lost))
                {
                    Reconcile(sessions);
                    nextLocate = now + 2000;
                }

                var settings = _settings;
                int version = Volatile.Read(ref _settingsVersion);
                bool burst = now < burstUntil;
                bool wantFast = false;
                bool autoHide = false;

                foreach (var session in sessions.Values)
                {
                    try
                    {
                        wantFast |= session.Tick(now, settings, version, layoutHint, burst);
                        autoHide |= session.AutoHideOn;
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"tick failed for 0x{session.Taskbar.Hwnd:X}: {ex}");
                    }
                }

                // The taskbar's background colour / transparency for what is on screen.
                if (now >= nextAppearance)
                {
                    nextAppearance = now + AppearanceCheckMs;
                    try
                    {
                        UpdateAppearance(settings, appearance, screen, blur, now);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("appearance update failed: " + ex.Message);
                    }
                }

                if (wantFast) burstUntil = Math.Max(burstUntil, now + BurstMs / 2);
                int wait = now < burstUntil ? FastTickMs : autoHide ? AutoHideIdleTickMs : IdleTickMs;
                _wake.WaitOne(wait);
            }
        }
        catch (Exception ex)
        {
            Log.Write("engine stopped on error: " + ex);
        }
        finally
        {
            try
            {
                appearance.Restore();
            }
            catch (Exception ex)
            {
                Log.Write("appearance restore failed: " + ex.Message);
            }
            foreach (var session in sessions.Values)
            {
                try
                {
                    session.Restore();
                    session.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Write("restore failed: " + ex.Message);
                }
            }
        }
    }

    private const int AppearanceCheckMs = 50;

    private static void UpdateAppearance(AppSettings settings, AppearanceClient client, ScreenWatcher screen,
                                         WallpaperBlur blur, long now)
    {
        var looks = settings.Appearance;
        if (!settings.Enabled || looks.NothingChanged)
        {
            // Windows' own look: nothing is loaded into Explorer for this (or it is told to undo).
            client.Show(new TaskbarLook(), now, null, monochromeIcons: false);
            return;
        }
        if (looks.AllWindowsDefault)
        {
            // Only the icons change.
            client.Show(new TaskbarLook(), now, null, looks.MonochromeIcons);
            return;
        }
        var (_, look) = AppearanceState.Resolve(looks, screen.Read());
        string? picture = null;
        if (look.Fill == TaskbarFill.Blur)
        {
            nint taskbar = TaskbarLocator.FindPrimary();
            if (taskbar != 0) picture = blur.PictureFor(taskbar, look.Argb(), look.BlurStrength, now);
        }
        client.Show(look, now, picture, looks.MonochromeIcons);
    }

    private static void Reconcile(Dictionary<nint, TaskbarSession> sessions)
    {
        var found = TaskbarLocator.FindAll();
        var alive = found.Select(t => t.Hwnd).ToHashSet();

        foreach (nint gone in sessions.Keys.Where(k => !alive.Contains(k) || sessions[k].Lost).ToList())
        {
            Log.Write($"taskbar 0x{gone:X} gone");
            sessions[gone].Dispose();
            sessions.Remove(gone);
        }

        foreach (var taskbar in found)
        {
            if (sessions.TryGetValue(taskbar.Hwnd, out var existing))
            {
                existing.UpdateWindow(taskbar);
                continue;
            }
            Log.Write($"taskbar 0x{taskbar.Hwnd:X} attached (primary={taskbar.IsPrimary}, input sites={taskbar.InputSites.Count})");
            sessions[taskbar.Hwnd] = new TaskbarSession(taskbar);
        }
    }
}
