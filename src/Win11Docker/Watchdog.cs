using System.Diagnostics;
using Win11Docker.Taskbar;

namespace Win11Docker;

/// <summary>
/// "--watchdog &lt;pid&gt;": a second copy of the exe that waits for the main instance to end and
/// un-clips the taskbar if it ended without saying goodbye (crash, End Task).
/// </summary>
internal static class Watchdog
{
    public static void StartFor(int pid)
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            using var _ = Process.Start(new ProcessStartInfo(exe, $"--watchdog {pid}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            Log.Write("watchdog could not be started: " + ex.Message);
        }
    }

    public static int Run(int pid)
    {
        // Opens the event the main instance created (or creates it if we got here first).
        using var clean = new EventWaitHandle(false, EventResetMode.ManualReset, Program.CleanExitEventName(pid));

        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit();
        }
        catch (ArgumentException)
        {
            // already gone
        }

        if (clean.WaitOne(0)) return 0; // clean exit: it restored the taskbar itself

        // If a new instance is already running, leave the taskbar to it.
        using var mutex = new Mutex(false, Program.InstanceMutexName);
        bool free;
        try
        {
            free = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            free = true;
        }
        if (!free) return 0;

        try
        {
            TaskbarShaper.ResetAll();
            AppearanceClient.RestoreAll();
            Notifications.NotificationSound.Restore();
            Notifications.NotificationMover.RevealAll();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
        return 0;
    }
}
