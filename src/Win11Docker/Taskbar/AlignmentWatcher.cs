using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Win11Docker.Taskbar;

/// <summary>
/// Watches the "Taskbar icon alignment" setting (centre or left). When it changes, the taskbar
/// is about to fly its icons to the other side; hearing about it from the setting itself lets
/// the pill widen before the icons start moving, rather than a few frames after.
/// </summary>
internal sealed class AlignmentWatcher : IDisposable
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ValueName = "TaskbarAl";
    private const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, [MarshalAs(UnmanagedType.Bool)] bool subtree,
        int filter, SafeWaitHandle evt, [MarshalAs(UnmanagedType.Bool)] bool asynchronous);

    private readonly Action<bool> _changed;
    private readonly RegistryKey? _key;
    private readonly AutoResetEvent _signal = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread? _thread;
    private bool _centred;

    /// <param name="changed">Called (on a background thread) with true for centred, false for left.</param>
    public AlignmentWatcher(Action<bool> changed)
    {
        _changed = changed;
        try
        {
            _key = Registry.CurrentUser.OpenSubKey(KeyPath);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            _key = null;
        }
        if (_key is null) return;

        _centred = ReadCentred();
        _thread = new Thread(Run) { IsBackground = true, Name = "Win11Docker.AlignmentWatcher" };
        _thread.Start();
    }

    /// <summary>Whether the icons are centred (the Windows default when the value is missing).</summary>
    public bool Centred => _centred;

    private bool ReadCentred()
    {
        try
        {
            return _key?.GetValue(ValueName) is not int v || v != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return _centred;
        }
    }

    private void Run()
    {
        var handles = new WaitHandle[] { _signal, _stop };
        while (true)
        {
            // Re-arm before reading, so a change between the read and the wait is not missed.
            if (RegNotifyChangeKeyValue(_key!.Handle, false, REG_NOTIFY_CHANGE_LAST_SET,
                                        _signal.SafeWaitHandle, true) != 0)
                return;
            if (WaitHandle.WaitAny(handles) == 1) return;

            bool centred = ReadCentred();
            if (centred == _centred) continue;
            _centred = centred;
            Log.Write($"taskbar alignment changed to {(centred ? "centre" : "left")}");
            try
            {
                _changed(centred);
            }
            catch (Exception ex)
            {
                Log.Write("alignment callback failed: " + ex.Message);
            }
        }
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return; // the app context can dispose twice on exit
        _disposed = true;
        _stop.Set();
        _thread?.Join(500);
        _key?.Dispose();
        _signal.Dispose();
        _stop.Dispose();
    }
}
