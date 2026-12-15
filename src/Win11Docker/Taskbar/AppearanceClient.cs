using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Win11Docker.Native;
using Win11Docker.Settings;

namespace Win11Docker.Taskbar;

/// <summary>
/// Talks to the small component that changes the taskbar's background from inside Explorer
/// (native/Win11DockerTAP). The component is only loaded into Explorer once a look other than
/// Windows' own is wanted; until then nothing is injected. Used on the engine thread.
/// </summary>
internal sealed class AppearanceClient
{
    private const string WindowClass = "Win11Docker.TAP.v4"; // keep in step with tap.cpp
    // Older versions that may still be loaded in this Explorer (restored on exit too).
    private static readonly string[] AllWindowClasses =
        { WindowClass, "Win11Docker.TAP.v3", "Win11Docker.TAP.v2", "Win11Docker.TAP.v1" };
    private const int CommandTag = 0x57444B31;               // 'WDK1'
    private static readonly Guid ComponentClsid = new("8FFD3A79-D250-41C6-94CE-88F2FFCF949E");

    [DllImport("Windows.UI.Xaml.dll", CharSet = CharSet.Unicode)]
    private static extern int InitializeXamlDiagnosticsEx(string endPointName, uint pid, string? xamlDiagnosticsDll,
        string tapDll, Guid tapClsid, string? initializationData);

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct Command
    {
        public uint Version;
        public uint Op;       // 1 apply, 2 restore
        public uint Fill;     // 0 original, 1 solid, 3 picture
        public uint Argb;
        public uint HideLine;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
        public uint GreyIcons; // 1 = icons in black and white (version 2)
        public uint SquareToasts; // op 4: 1 = notification pop-ups with square corners (version 3)
    }

    /// <summary>
    /// Tells the component in the notification host (process <paramref name="pid"/>) whether
    /// notification pop-ups get square corners. Loads it there first only if <paramref name="square"/>.
    /// </summary>
    internal enum ToastResult { Done, OtherCopy, Failed }

    internal static ToastResult SetSquareToasts(uint pid, bool square, bool tryLoading)
    {
        // Loading only works while the host is awake (a notification is showing); until then a copy
        // of an earlier Win11 Docker build that is already there is told as well, if there is one.
        nint component = FindComponent(pid);
        if (component != 0) return PostSquareToasts(component, square) ? ToastResult.Done : ToastResult.Failed;
        if (square && tryLoading)
        {
            AllowPackagedApps();
            component = Inject(pid);
            if (component != 0) return PostSquareToasts(component, square) ? ToastResult.Done : ToastResult.Failed;
        }
        component = FindAnyComponent(pid);
        if (component != 0)
        {
            // Sent as well as posted: a copy that is not this build may know only the sent form.
            PostSquareToasts(component, square);
            SendCommand(component, new Command { Version = 3, Op = 4, Path = "", SquareToasts = square ? 1u : 0u });
            return ToastResult.OtherCopy;
        }
        // Never loaded there: corners are Windows' own already.
        return square ? ToastResult.Failed : ToastResult.Done;
    }

    /// <summary>
    /// The notification host is a packaged app that Windows suspends while no notification is
    /// showing, so it cannot answer a sent message then. A posted one waits in its queue and is
    /// handled the moment it wakes for the next notification. (Keep in step with tap.cpp.)
    /// </summary>
    private const int SquareToastsMessage = Win32.WM_APP + 0x57;

    private static bool PostSquareToasts(nint window, bool square) =>
        Win32.PostMessage(window, SquareToastsMessage, square ? 1 : 0, CommandTag);

    private string? _lastSent;      // what the component in the current Explorer was last told
    private uint _lastPid;
    private long _nextAttempt;      // after a failed injection, wait before trying again
    private int _failures;

    /// <summary>
    /// Shows <paramref name="look"/> on the taskbar (Windows' own look restores the original).
    /// For Blur, <paramref name="picture"/> is the prepared picture (null: show the tint colour).
    /// <paramref name="monochromeIcons"/> shows the icons in black and white.
    /// </summary>
    public void Show(TaskbarLook look, long now, string? picture, bool monochromeIcons)
    {
        uint pid = ExplorerPid();
        if (pid == 0) return;
        if (pid != _lastPid)
        {
            _lastPid = pid;
            _lastSent = null; // a new Explorer: nothing applied there yet
            _failures = 0;
            _nextAttempt = 0;
        }

        bool nothing = look.IsWindowsDefault && !monochromeIcons;
        string key = nothing ? "default"
            : look.IsWindowsDefault ? "default:grey"
            : $"{look.Fill}:{look.Argb():X8}:{look.ShowLine}:{picture}" + (monochromeIcons ? ":grey" : "");
        if (key == _lastSent) return;

        nint component = FindComponent(pid);
        if (nothing)
        {
            // Nothing to do unless the component is there and showing something else.
            if (component != 0 && Send(component, op: 2, look, null, false)) _lastSent = key;
            else if (component == 0) _lastSent = key;
            return;
        }

        if (component == 0)
        {
            if (now < _nextAttempt) return;
            component = Inject(pid);
            if (component == 0)
            {
                // Right after Explorer starts its taskbar is not ready for a few seconds: retry
                // quickly at first, then back off.
                _failures++;
                _nextAttempt = now + (_failures <= 10 ? 1000 : 10000);
                return;
            }
            _failures = 0;
        }

        if (Send(component, op: 1, look, picture, monochromeIcons))
        {
            _lastSent = key;
            Log.Write($"taskbar look: {key}");
        }
    }

    /// <summary>Puts Windows' own look back in the current Explorer, if the component is loaded.</summary>
    public void Restore()
    {
        RestoreAll();
        _lastSent = null;
    }

    /// <summary>For --restore and the watchdog: undo any look in every loaded component.</summary>
    public static void RestoreAll()
    {
        foreach (string cls in AllWindowClasses)
        {
            nint w = 0;
            while ((w = Win32.FindWindowEx(Win32.HWND_MESSAGE, w, cls, null)) != 0)
            {
                // Square notification corners too (posted: the notification host may be suspended).
                if (cls == WindowClass) PostSquareToasts(w, false);
                Send(w, op: 2, new TaskbarLook(), null, false);
            }
        }
    }

    private static uint ExplorerPid()
    {
        nint taskbar = TaskbarLocator.FindPrimary();
        if (taskbar == 0) return 0;
        Win32.GetWindowThreadProcessId(taskbar, out uint pid);
        return pid;
    }

    /// <summary>
    /// Development: loads the component into process <paramref name="pid"/> (if it is not there yet)
    /// and has it write the XAML elements it knows of to <paramref name="path"/>.
    /// </summary>
    public static bool DumpTree(uint pid, string path)
    {
        AllowPackagedApps();
        nint component = FindComponent(pid);
        if (component == 0) component = Inject(pid);
        if (component == 0) return false;
        Thread.Sleep(1500); // let it hear about the existing tree
        var command = new Command { Version = 2, Op = 3, Path = path };
        return SendCommand(component, command);
    }

    /// <summary>
    /// The window of this build's component in process <paramref name="pid"/>. Each build's window
    /// is titled with its file name, so an older copy still loaded there is never used.
    /// </summary>
    internal static nint FindComponent(uint pid)
    {
        string? dll = ExtractComponent();
        if (dll is null) return 0;
        string title = Path.GetFileName(dll);
        nint w = 0;
        while ((w = Win32.FindWindowEx(Win32.HWND_MESSAGE, w, WindowClass, title)) != 0)
        {
            Win32.GetWindowThreadProcessId(w, out uint owner);
            if (owner == pid) return w;
        }
        return 0;
    }

    /// <summary>The window of any build's component (of the current command version) in process <paramref name="pid"/>.</summary>
    private static nint FindAnyComponent(uint pid)
    {
        nint w = 0;
        while ((w = Win32.FindWindowEx(Win32.HWND_MESSAGE, w, WindowClass, null)) != 0)
        {
            Win32.GetWindowThreadProcessId(w, out uint owner);
            if (owner == pid) return w;
        }
        return 0;
    }

    private static bool Send(nint window, uint op, TaskbarLook look, string? picture, bool monochromeIcons)
    {
        uint fill = look.Fill switch
        {
            TaskbarFill.Normal => 0u,
            TaskbarFill.Blur when picture is not null => 3u, // picture
            _ => 1u,                                         // solid colour (also Blur without a picture)
        };
        var command = new Command
        {
            Version = 2,
            Op = op,
            Fill = fill,
            Argb = look.Argb(),
            HideLine = look.ShowLine ? 0u : 1u,
            Path = fill == 3u ? picture! : "",
            GreyIcons = monochromeIcons ? 1u : 0u,
        };
        return SendCommand(window, command);
    }

    private static bool SendCommand(nint window, Command command)
    {
        int size = Marshal.SizeOf<Command>();
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(command, buffer, false);
            var data = new Win32.COPYDATASTRUCT { dwData = CommandTag, cbData = size, lpData = buffer };
            return Win32.SendMessageTimeout(window, Win32.WM_COPYDATA, 0, ref data, Win32.SMTO_ABORTIFHUNG, 1000, out _) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Lets packaged, sandboxed processes (the one that shows notifications is one) read the
    /// component's folder, which they otherwise cannot, so the component can be loaded there.
    /// Read and run only: they cannot change anything in it.
    /// </summary>
    internal static void AllowPackagedApps()
    {
        try
        {
            if (ExtractComponent() is not { } dll) return;
            var dir = new DirectoryInfo(Path.GetDirectoryName(dll)!);
            var security = dir.GetAccessControl();
            var packages = new SecurityIdentifier("S-1-15-2-1"); // ALL APPLICATION PACKAGES
            const FileSystemRights rights = FileSystemRights.ReadAndExecute;
            bool allowed = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.IdentityReference == packages && r.AccessControlType == AccessControlType.Allow
                          && (r.FileSystemRights & rights) == rights
                          && r.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit));
            if (allowed) return;
            security.AddAccessRule(new FileSystemAccessRule(packages, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            dir.SetAccessControl(security);
            Log.Write("the appearance component's folder is readable by packaged apps now");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException)
        {
            Log.Write("could not open the appearance component's folder to packaged apps: " + ex.Message);
        }
    }

    /// <summary>Loads the component into a process (Explorer, or the notification host) and waits for it to be ready.</summary>
    internal static nint Inject(uint pid)
    {
        string? dll = ExtractComponent();
        if (dll is null) return 0;

        int hr = -1;
        for (int i = 1; i <= 10 && hr != 0; i++)
        {
            try
            {
                hr = InitializeXamlDiagnosticsEx($"VisualDiagConnection{i}", pid, null, dll, ComponentClsid, null);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Log.Write("this Windows has no XAML diagnostics: " + ex.Message);
                return 0;
            }
        }
        Log.Write($"loading the appearance component into process {pid}: 0x{hr:X8}");
        if (hr != 0) return 0;

        for (int i = 0; i < 40; i++)
        {
            nint w = FindComponent(pid);
            if (w != 0) return w;
            Thread.Sleep(50);
        }
        Log.Write("the appearance component did not answer");
        return 0;
    }

    /// <summary>
    /// Writes the component (embedded in this exe) to %LOCALAPPDATA%\Win11Docker\tap, named by its
    /// content hash: Explorer keeps a loaded copy locked, so a newer build needs a new file name.
    /// </summary>
    private static string? _extracted;

    private static string? ExtractComponent()
    {
        if (_extracted is not null && File.Exists(_extracted)) return _extracted;
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Win11DockerTAP.dll");
            if (stream is null)
            {
                Log.Write("this build has no appearance component");
                return null;
            }
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            byte[] bytes = memory.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Win11Docker", "tap");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"Win11DockerTAP-{hash}.dll");
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            return _extracted = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("could not write the appearance component: " + ex.Message);
            return null;
        }
    }
}
