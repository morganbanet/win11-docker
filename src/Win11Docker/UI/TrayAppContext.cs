using System.Drawing.Drawing2D;
using Win11Docker.Native;
using Win11Docker.Notifications;
using Win11Docker.Settings;
using Win11Docker.Taskbar;

namespace Win11Docker.UI;

/// <summary>The running app: tray icon, menu, settings window, engine and system-event plumbing.</summary>
internal sealed class TrayAppContext : ApplicationContext
{
    private readonly Control _ui = new();          // for marshalling back to the UI thread
    private readonly Engine _engine;
    private readonly ShellEvents _events;
    private readonly AlignmentWatcher _alignment;
    private readonly NotificationMover _notifications = new();
    private readonly ToastCorners _toastCorners = new();
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _enabledItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly System.Windows.Forms.Timer _saveTimer;
    private readonly EventWaitHandle _quitEvent;
    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _cleanExitEvent;
    private readonly RegisteredWaitHandle _quitWait;
    private readonly RegisteredWaitHandle _showWait;

    private AppSettings _settings;
    private SettingsWindow? _window;
    private bool _shutDown;

    public TrayAppContext()
    {
        _ = _ui.Handle; // create the handle on the UI thread

        _settings = AppSettings.Load();
        _engine = new Engine(_settings);
        _events = new ShellEvents(_engine);
        _alignment = new AlignmentWatcher(_engine.NotifyAlignmentChanged);

        _saveTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _settings.Save();
        };

        _enabledItem = new ToolStripMenuItem("Enabled") { Checked = _settings.Enabled, CheckOnClick = true };
        _enabledItem.CheckedChanged += (_, _) => Apply(_settings with { Enabled = _enabledItem.Checked });

        _startupItem = new ToolStripMenuItem("Start with Windows") { Checked = Startup.IsEnabled(), CheckOnClick = true };
        _startupItem.CheckedChanged += (_, _) => Startup.Set(_startupItem.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_enabledItem);
        menu.Items.Add(new ToolStripMenuItem("Settings...", null, (_, _) => ShowSettings()));
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => Exit()));

        _icon = new NotifyIcon
        {
            Icon = CreateIcon(_settings.SettingsTheme),
            Text = "Win11 Docker",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowSettings();

        int pid = Environment.ProcessId;
        _cleanExitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, Program.CleanExitEventName(pid));
        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEventName);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowSettingsEventName);
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitEvent, (_, _) => Post(Exit), null, -1, true);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Post(ShowSettings), null, -1, false);

        _engine.Start();
        _notifications.PopupShown += _toastCorners.Kick;
        ApplyNotifications();
        Watchdog.StartFor(pid);
        Log.Write("started");
    }

    private void Post(Action action)
    {
        try
        {
            if (_ui.IsHandleCreated) _ui.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // shutting down
        }
    }

    private void Apply(AppSettings settings)
    {
        if (settings == _settings) return;
        bool newTheme = settings.SettingsTheme != _settings.SettingsTheme;
        _settings = settings;
        if (newTheme)
        {
            // The tray icon wears the settings theme too.
            var old = _icon.Icon;
            _icon.Icon = CreateIcon(settings.SettingsTheme);
            old?.Dispose();
        }
        _engine.UpdateSettings(settings);
        ApplyNotifications();
        if (_enabledItem.Checked != settings.Enabled) _enabledItem.Checked = settings.Enabled;
        _saveTimer.Stop();
        _saveTimer.Start(); // debounce: sliders fire many changes
    }

    private void ApplyNotifications()
    {
        _notifications.Update(_settings.Enabled, _settings.NotificationCorner, _settings.NotificationSound,
                              _settings.NotificationSquareCorners);
        _toastCorners.Update(_settings.Enabled && _settings.NotificationSquareCorners);
        NotificationSound.Update(_settings.Enabled && _settings.NotificationSound);
    }

    private void ShowSettings()
    {
        if (_shutDown) return;
        if (_window is null)
        {
            _window = new SettingsWindow(_settings);
            _window.SettingsChanged += Apply;
            _window.Closed += (_, _) => _window = null;
            // Keyboard input for a WPF window shown from a WinForms message loop.
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(_window);
        }
        _window.Show();
        if (_window.WindowState == System.Windows.WindowState.Minimized) _window.WindowState = System.Windows.WindowState.Normal;
        _window.Activate();
        Win32.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(_window).Handle);
    }

    private void Exit()
    {
        Shutdown();
        ExitThread();
    }

    /// <summary>Stops the engine (which restores the taskbar) and removes the tray icon. Idempotent.</summary>
    public void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        try
        {
            if (_saveTimer.Enabled)
            {
                _saveTimer.Stop();
                _settings.Save();
            }
            _engine.Stop();
            _notifications.Dispose();
            _toastCorners.Dispose();
            NotificationSound.Restore();
            _cleanExitEvent.Set(); // tells the watchdog there is nothing to clean up
            _icon.Visible = false;
            Log.Write("stopped");
        }
        catch (Exception ex)
        {
            Log.Write("shutdown error: " + ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shutdown();
            _quitWait.Unregister(null);
            _showWait.Unregister(null);
            _events.Dispose();
            _alignment.Dispose();
            _window?.Close();
            _icon.Dispose();
            _saveTimer.Dispose();
            _quitEvent.Dispose();
            _showEvent.Dispose();
            _cleanExitEvent.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon CreateIcon(WindowTheme theme) => IconArt.TrayIcon(theme);
}
