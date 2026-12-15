using Win11Docker.Taskbar;

namespace Win11Docker;

internal static class Program
{
    public const string InstanceMutexName = @"Local\Win11Docker.Instance";
    public const string QuitEventName = @"Local\Win11Docker.Quit";
    public const string ShowSettingsEventName = @"Local\Win11Docker.ShowSettings";

    public static string CleanExitEventName(int pid) => $@"Local\Win11Docker.CleanExit.{pid}";

    [STAThread]
    private static int Main(string[] args)
    {
        string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        string? logPath = ArgValue(args, "--log");

        switch (verb)
        {
            case "--restore":
                return Restore();

            case "--write-icon": // development: --write-icon <file.ico> [Dark|Cafe] regenerates the exe's icon from UI/IconArt.cs
                if (args.Length < 2) return 1;
                var iconTheme = args.Length > 2 && Enum.TryParse<UI.WindowTheme>(args[2], true, out var t) ? t : UI.WindowTheme.Dark;
                File.WriteAllBytes(args[1], UI.IconArt.BuildIco(iconTheme));
                return 0;

            case "--dump-xaml": // development: --dump-xaml <process name> <file>
            {
                if (args.Length < 3) return 1;
                Log.Init(logPath);
                var process = System.Diagnostics.Process.GetProcessesByName(args[1])
                    .FirstOrDefault(p => p.SessionId == System.Diagnostics.Process.GetCurrentProcess().SessionId);
                if (process is null) return 2;
                return AppearanceClient.DumpTree((uint)process.Id, Path.GetFullPath(args[2])) ? 0 : 3;
            }

            case "--watchdog":
                return args.Length > 1 && int.TryParse(args[1], out int pid) ? Watchdog.Run(pid) : 1;

            case "--probe":
                Log.Init(logPath);
                return OnMtaThread(Spike.Probe);

            case "--spike-region":
            {
                Log.Init(logPath);
                int seconds = args.Length > 1 && int.TryParse(args[1], out int s) ? Math.Clamp(s, 1, 600) : 30;
                string mode = ArgValue(args, "--mode") ?? "pills";
                bool reapply = !args.Contains("--no-reapply");
                return OnMtaThread(() => Spike.SpikeRegion(seconds, mode, reapply));
            }

            case "--trace":
            {
                Log.Init(logPath);
                int seconds = args.Length > 1 && int.TryParse(args[1], out int s) ? Math.Clamp(s, 1, 600) : 30;
                return OnMtaThread(() => Spike.Trace(seconds));
            }

            default:
                return RunApp(logPath);
        }
    }

    private static int RunApp(string? logPath)
    {
        using var mutex = new Mutex(false, InstanceMutexName);
        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true; // the previous instance died without releasing it
        }

        if (!owned)
        {
            // Already running: ask that instance to show its settings window.
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var show))
            {
                // This process was just launched by the user, so it may hand over the right to
                // come to the front.
                Native.Win32.AllowSetForegroundWindow(-1);
                show.Set();
                show.Dispose();
            }
            return 0;
        }

        try
        {
            Log.Init(logPath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            using var context = new UI.TrayAppContext();
            Application.ThreadException += (_, e) =>
            {
                Log.Write("unhandled UI exception: " + e.Exception);
                context.Shutdown();
                Application.ExitThread();
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Log.Write("unhandled exception: " + e.ExceptionObject);
                context.Shutdown();
            };

            Application.Run(context);
        }
        finally
        {
            mutex.ReleaseMutex();
        }

        // Everything is put back and saved. Parts of Windows the app used (UI Automation, audio,
        // WPF's renderer) have been seen to keep the process alive while they unload, which left
        // it running after "stopped" and blocked the installer from replacing the exe. Nothing is
        // left to do, so end the process here.
        Log.Write("exited");
        Native.Win32.TerminateProcess(Native.Win32.GetCurrentProcess(), 0);
        return 0;
    }

    /// <summary>Stops a running instance (if any) and removes the clipping from every taskbar.</summary>
    private static int Restore()
    {
        if (EventWaitHandle.TryOpenExisting(QuitEventName, out var quit))
        {
            quit.Set();
            quit.Dispose();
            // Wait for that instance to finish so it cannot re-apply after we restore.
            using var mutex = new Mutex(false, InstanceMutexName);
            try
            {
                if (mutex.WaitOne(5000)) mutex.ReleaseMutex();
            }
            catch (AbandonedMutexException)
            {
                mutex.ReleaseMutex();
            }
        }
        TaskbarShaper.ResetAll();
        AppearanceClient.RestoreAll();
        Notifications.NotificationSound.Restore();
        Notifications.NotificationMover.RevealAll();
        return 0;
    }

    private static int OnMtaThread(Func<int> work)
    {
        int result = 1;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                Log.Write("FAILED: " + ex);
                result = 3;
            }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
