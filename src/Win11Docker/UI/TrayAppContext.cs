using System.Drawing.Drawing2D;
using Win11Docker.Native;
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
    private SettingsForm? _form;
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
            Icon = CreateIcon(),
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
        _settings = settings;
        _engine.UpdateSettings(settings);
        if (_enabledItem.Checked != settings.Enabled) _enabledItem.Checked = settings.Enabled;
        _saveTimer.Stop();
        _saveTimer.Start(); // debounce: sliders fire many changes
    }

    private void ShowSettings()
    {
        if (_shutDown) return;
        if (_form is null || _form.IsDisposed)
        {
            _form = new SettingsForm(_settings);
            _form.SettingsChanged += Apply;
            _form.FormClosed += (_, _) => _form = null;
        }
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
        Win32.SetForegroundWindow(_form.Handle);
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
            _form?.Dispose();
            _icon.Dispose();
            _saveTimer.Dispose();
            _quitEvent.Dispose();
            _showEvent.Dispose();
            _cleanExitEvent.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Draws the tray icon: a long pill and a short pill.</summary>
    private static Icon CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(0, 120, 215));
            FillPill(g, brush, new Rectangle(1, 10, 19, 12));
            FillPill(g, brush, new Rectangle(23, 10, 8, 12));
        }

        nint handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            Win32.DestroyIcon(handle);
        }
    }

    private static void FillPill(Graphics g, Brush brush, Rectangle r)
    {
        int d = Math.Min(r.Height, r.Width);
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 90, 180);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
        path.CloseFigure();
        g.FillPath(brush, path);
    }
}
