using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>
/// A hidden top-level window on the UI thread that turns system events into engine hints:
/// explorer restarts (TaskbarCreated), windows opening/closing (shell hook), the taskbar moving
/// (WinEvent hook) and display/setting changes. Polling still works without any of these; they
/// only make the reaction faster.
/// </summary>
internal sealed class ShellEvents : NativeWindow, IDisposable
{
    private readonly Engine _engine;
    private readonly uint _taskbarCreated;
    private readonly uint _shellHook;
    private readonly Win32.WinEventDelegate _callback; // kept alive for the lifetime of the hook
    private nint _hook;
    private bool _shellHookRegistered;

    public ShellEvents(Engine engine)
    {
        _engine = engine;
        _callback = OnWinEvent;

        // Must be a real top-level window (not message-only) to receive broadcast messages.
        CreateHandle(new CreateParams
        {
            Caption = "Win11Docker.Events",
            Style = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExStyle = 0x00000080,               // WS_EX_TOOLWINDOW
        });

        _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
        _shellHook = Win32.RegisterWindowMessage("SHELLHOOK");
        _shellHookRegistered = Win32.RegisterShellHookWindow(Handle);
        Rehook();
    }

    protected override void WndProc(ref Message m)
    {
        uint msg = unchecked((uint)m.Msg);
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            Log.Write("explorer (re)created the taskbar");
            Rehook();
            _engine.NotifyTaskbarsMayHaveChanged();
        }
        else if (msg == _shellHook && _shellHook != 0)
        {
            switch ((int)m.WParam)
            {
                case Win32.HSHELL_WINDOWCREATED:
                case Win32.HSHELL_WINDOWDESTROYED:
                case Win32.HSHELL_WINDOWACTIVATED:
                case Win32.HSHELL_RUDEAPPACTIVATED:
                    _engine.NotifyLayoutMayHaveChanged();
                    break;
            }
        }
        else if (m.Msg is Win32.WM_DISPLAYCHANGE or Win32.WM_SETTINGCHANGE)
        {
            _engine.NotifyTaskbarsMayHaveChanged();
        }

        base.WndProc(ref m);
    }

    /// <summary>(Re)installs the location-change hook on the current explorer process.</summary>
    private void Rehook()
    {
        Unhook();
        nint taskbar = TaskbarLocator.FindPrimary();
        if (taskbar == 0) return;
        Win32.GetWindowThreadProcessId(taskbar, out uint pid);
        if (pid == 0) return;
        _hook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE,
                                      0, _callback, pid, 0, Win32.WINEVENT_OUTOFCONTEXT);
    }

    private void Unhook()
    {
        if (_hook != 0) Win32.UnhookWinEvent(_hook);
        _hook = 0;
    }

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW || hwnd == 0) return;
        if (TaskbarLocator.IsTaskbarClass(Win32.ClassName(hwnd))) _engine.NotifyTaskbarMoved();
    }

    public void Dispose()
    {
        Unhook();
        if (_shellHookRegistered && Handle != 0) Win32.DeregisterShellHookWindow(Handle);
        _shellHookRegistered = false;
        if (Handle != 0) DestroyHandle();
    }
}
