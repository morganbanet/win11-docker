using System.Diagnostics;
using Win11Docker.Taskbar;

namespace Win11Docker.Notifications;

/// <summary>
/// Square corners for notification pop-ups. The pop-ups are drawn by ShellExperienceHost, so the
/// appearance component (the one that styles the taskbar) is loaded there and told to set the
/// corner radius of the pop-up's card to zero. It is only loaded once square corners are wanted.
/// Work happens on a pool thread: loading the component can take a second or two.
/// </summary>
internal sealed class ToastCorners : IDisposable
{
    private const string HostProcess = "ShellExperienceHost";

    private readonly object _lock = new();
    private readonly System.Threading.Timer _check;
    private volatile bool _square;
    private uint _appliedPid;        // the host told about the current wish (0 = none yet)
    private bool _appliedSquare;
    private bool _ownCopy;           // this build's component is loaded in the host (not only another build's)
    private int _awakeTries;         // loading attempts made while a notification showed, for this host
    private long _nextAttempt;
    private int _failures;

    public ToastCorners()
    {
        // The host restarts now and then (and with Explorer): keep checking while corners are square.
        _check = new System.Threading.Timer(_ => Ensure(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Update(bool square)
    {
        lock (_lock)
        {
            if (square == _square && (_appliedPid != 0 || !square)) return;
            _square = square;
            _appliedPid = 0;
            _failures = 0;
            _nextAttempt = 0;
        }
        // Always ticking (cheap once done): it also catches a change that came in while busy.
        _check.Change(0, 5000);
    }

    /// <summary>
    /// A notification popped up, so the host is awake (Windows suspends it otherwise, and the
    /// component can only be loaded into it while awake): try again now if that is still to do.
    /// </summary>
    public void Kick()
    {
        if (!_square) return;
        ThreadPool.QueueUserWorkItem(_ => Ensure(awake: true));
    }

    private void Ensure(bool awake = false)
    {
        if (!Monitor.TryEnter(_lock)) return; // already at it (the timer comes back)
        try
        {
            uint pid = HostPid();
            if (pid == 0) return;
            if (pid != _appliedPid)
            {
                _ownCopy = false;
                _awakeTries = 0;
            }
            bool square = _square;
            bool told = pid == _appliedPid && square == _appliedSquare;
            // Done, unless only another build's copy was told and this build's could still be loaded.
            if (told && (_ownCopy || !square)) return;

            long now = Environment.TickCount64;
            bool load = square && (awake ? _awakeTries < 3 : now >= _nextAttempt);
            if (told && !load) return;
            if (!told && !load && now < _nextAttempt) return;
            if (awake && load) _awakeTries++;

            var result = AppearanceClient.SetSquareToasts(pid, square, load);
            if (result != AppearanceClient.ToastResult.Failed)
            {
                bool own = result == AppearanceClient.ToastResult.Done;
                if (!told || own != _ownCopy)
                    Log.Write($"notification corners: {(square ? "square" : "Windows' own")} (host {pid}" +
                              (own ? ")" : ", through a copy of another Win11 Docker build)"));
                _appliedPid = pid;
                _appliedSquare = square;
                _ownCopy = own && square;
                if (own) _failures = 0;
            }
            if (result != AppearanceClient.ToastResult.Done && load && !awake)
            {
                // Loading fails while Windows has the host suspended (no notification showing);
                // the next notification tries again (Kick).
                _failures++;
                _nextAttempt = now + (_failures <= 3 ? 5000 : 120000);
                if (_failures == 1 || _failures == 4)
                    Log.Write($"notification corners: could not load into the notification host ({pid}) yet; " +
                              "trying again when a notification shows");
            }
        }
        catch (Exception ex)
        {
            Log.Write("notification corners: " + ex.Message);
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }

    private static uint HostPid()
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName(HostProcess))
        {
            using (p)
                if (p.SessionId == session) return (uint)p.Id;
        }
        return 0;
    }

    /// <summary>Puts Windows' own corners back (on exit).</summary>
    public void Dispose()
    {
        _check.Dispose();
        lock (_lock)
        {
            _square = false;
            uint pid = HostPid();
            if (pid != 0 && _appliedSquare) AppearanceClient.SetSquareToasts(pid, false, tryLoading: false);
            _appliedPid = 0;
            _appliedSquare = false;
        }
    }
}
