using System.Diagnostics;
using Win11Docker.Native;
using Win11Docker.Taskbar;

namespace Win11Docker;

/// <summary>
/// Diagnostic verbs. --probe and --trace only read; --spike-region temporarily clips the taskbar
/// and always restores it. They log to the file given with --log (default: the normal log file).
/// </summary>
internal static class Spike
{
    /// <summary>Read-only dump of every taskbar: window, region, measured layout, resulting pills.</summary>
    public static int Probe()
    {
        var taskbars = TaskbarLocator.FindAll();
        Log.Write($"taskbars found: {taskbars.Count}; auto-hide setting: {Win32.IsTaskbarAutoHide()}");
        foreach (var tb in taskbars)
        {
            var window = Win32.WindowRect(tb.Hwnd) ?? default;
            var (type, box) = Win32.RegionInfo(tb.Hwnd);
            uint dpi = Win32.GetDpiForWindow(tb.Hwnd);
            Log.Write($"taskbar 0x{tb.Hwnd:X} primary={tb.IsPrimary} window={window} monitor={Win32.MonitorRect(tb.Hwnd)} " +
                      $"dpi={dpi} region={type}:{box} inputSites={tb.InputSites.Count} trayNotify=0x{tb.TrayNotify:X}");

            var reader = new TaskbarLayoutReader();
            var sw = Stopwatch.StartNew();
            var layout = reader.Read(tb, window);
            double readMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var probe = reader.Probe();
            double probeMs = sw.Elapsed.TotalMilliseconds;
            Log.Write($"  layout: {(layout is null ? "UNMEASURABLE" : layout.ToString())}  (read {readMs:F1} ms)");
            Log.Write($"  probe: {(probe is null ? "none" : $"left={probe.Value.Left} width={probe.Value.Width}")}  ({probeMs:F2} ms)");
            if (layout is not null)
            {
                var pills = RegionBuilder.Build(window.Width, window.Height, layout.Segments, new ShapeSettings(), dpi / 96.0);
                Log.Write("  pills: " + string.Join(" ", pills.Select(p => $"{p.Kind}{p.Rect} r={p.Radius}")));
            }
        }
        return 0;
    }

    /// <summary>
    /// Applies pills (or another test shape) for a while, logging whether the region holds and
    /// how the taskbar window behaves, then restores.
    /// mode: pills | strips | apps | tray | empty.  reapply: put the region back when explorer resets it.
    /// </summary>
    public static int SpikeRegion(int seconds, string mode, bool reapply)
    {
        var taskbars = TaskbarLocator.FindAll();
        if (taskbars.Count == 0)
        {
            Log.Write("no taskbar found");
            return 1;
        }

        var entries = new List<(TaskbarWindow Tb, TaskbarShaper Shaper, List<Pill> Pills, TaskbarLayoutReader Reader)>();
        var clock = Stopwatch.StartNew();
        try
        {
            foreach (var tb in taskbars)
            {
                var window = Win32.WindowRect(tb.Hwnd) ?? default;
                double scale = Win32.GetDpiForWindow(tb.Hwnd) / 96.0;
                var reader = new TaskbarLayoutReader();
                var layout = reader.Read(tb, window);
                if (layout is null)
                {
                    Log.Write($"taskbar 0x{tb.Hwnd:X}: unmeasurable, skipped");
                    continue;
                }

                var pills = RegionBuilder.Build(window.Width, window.Height, layout.Segments, new ShapeSettings(), scale);
                int strip = (int)Math.Round(4 * scale);
                List<Pill> shape = mode switch
                {
                    "strips" => pills.Select(p => new Pill(p.Kind, new RectI(p.Rect.Left, 0, p.Rect.Right, strip), 0)).ToList(),
                    "apps" => pills.Where(p => p.Kind == SegmentKind.Apps).ToList(),
                    "tray" => pills.Where(p => p.Kind == SegmentKind.Tray).ToList(),
                    "empty" => new List<Pill>(),
                    _ => pills,
                };

                var shaper = new TaskbarShaper(tb.Hwnd);
                bool ok = shaper.Apply(shape, clock.ElapsedMilliseconds);
                Log.Write($"taskbar 0x{tb.Hwnd:X}: layout {layout}; applied mode={mode} ok={ok}: " +
                          string.Join(" ", shape.Select(p => $"{p.Kind}{p.Rect} r={p.Radius}")));
                entries.Add((tb, shaper, shape, reader));
            }

            var last = new Dictionary<nint, string>();
            int resets = 0;
            long deadline = seconds * 1000L;
            long nextAppBar = 0;
            bool autoHide = Win32.IsTaskbarAutoHide();
            while (clock.ElapsedMilliseconds < deadline)
            {
                Thread.Sleep(8);
                long now = clock.ElapsedMilliseconds;
                if (now >= nextAppBar)
                {
                    autoHide = Win32.IsTaskbarAutoHide();
                    nextAppBar = now + 500;
                }
                foreach (var (tb, shaper, shape, reader) in entries)
                {
                    string state = Describe(tb.Hwnd, reader, autoHide);
                    if (!last.TryGetValue(tb.Hwnd, out var prev) || prev != state)
                    {
                        Log.Write($"[{now,6}] 0x{tb.Hwnd:X} {state}");
                        last[tb.Hwnd] = state;
                    }
                    if (!shaper.IsOurs())
                    {
                        resets++;
                        var (type, box) = Win32.RegionInfo(tb.Hwnd);
                        Log.Write($"[{now,6}] 0x{tb.Hwnd:X} REGION RESET by explorer -> {type}:{box} (reset #{resets})");
                        if (reapply) shaper.Apply(shape, now);
                        else return 2;
                    }
                }
            }
            Log.Write($"done: {resets} region reset(s) in {seconds} s");
            return 0;
        }
        finally
        {
            foreach (var entry in entries) entry.Shaper.Restore();
            Log.Write("restored");
        }
    }

    /// <summary>Read-only: logs every change of window position, region, icon strip and cursor band.</summary>
    public static int Trace(int seconds)
    {
        var taskbars = TaskbarLocator.FindAll();
        var readers = taskbars.ToDictionary(t => t.Hwnd, t =>
        {
            var r = new TaskbarLayoutReader();
            var layout = r.Read(t, Win32.WindowRect(t.Hwnd) ?? default);
            Log.Write($"taskbar 0x{t.Hwnd:X}: layout {(layout is null ? "UNMEASURABLE" : layout.ToString())}");
            return r;
        });

        var clock = Stopwatch.StartNew();
        var last = new Dictionary<nint, string>();
        long nextAppBar = 0;
        bool autoHide = false;
        while (clock.ElapsedMilliseconds < seconds * 1000L)
        {
            Thread.Sleep(8);
            long now = clock.ElapsedMilliseconds;
            if (now >= nextAppBar)
            {
                autoHide = Win32.IsTaskbarAutoHide();
                nextAppBar = now + 500;
            }
            foreach (var tb in taskbars)
            {
                string state = Describe(tb.Hwnd, readers[tb.Hwnd], autoHide);
                if (!last.TryGetValue(tb.Hwnd, out var prev) || prev != state)
                {
                    Log.Write($"[{now,6}] 0x{tb.Hwnd:X} {state}");
                    last[tb.Hwnd] = state;
                }
            }
        }
        return 0;
    }

    private static string Describe(nint hwnd, TaskbarLayoutReader reader, bool autoHide)
    {
        var window = Win32.WindowRect(hwnd) ?? default;
        var monitor = Win32.MonitorRect(hwnd);
        var (type, box) = Win32.RegionInfo(hwnd);
        var probe = reader.Probe();
        Win32.GetCursorPos(out var cursor);
        bool top = AutoHideController.IsDockedTop(window, monitor);
        int bandTop = top ? monitor.Top : monitor.Bottom - window.Height;
        bool inBand = cursor.X >= window.Left && cursor.X < window.Right
                      && cursor.Y >= bandTop && cursor.Y < bandTop + window.Height;
        bool atEdge = top ? cursor.Y < monitor.Top + 2 : cursor.Y >= monitor.Bottom - 2;
        // Coarse on purpose (100 px columns, edge row or not) so cursor movement does not flood the log.
        string cursorText = inBand
            ? $"cursor=band(x~{cursor.X / 100 * 100}{(atEdge ? ",edge" : "")})"
            : "cursor=away";
        string strip = probe is null ? "strip=none" : $"strip={probe.Value.Left}+{probe.Value.Width}";
        // The pills as they are right now, along the taskbar's middle row.
        string row = Win32.RegionRow(hwnd, window.Height / 2, window.Width);
        return $"window={window} region={type}:{box} pills=[{row}] {strip} autohide={autoHide} {cursorText}";
    }
}
