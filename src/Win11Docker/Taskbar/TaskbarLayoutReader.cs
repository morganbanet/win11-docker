using System.Runtime.InteropServices;
using Win11Docker.Native;

namespace Win11Docker.Taskbar;

/// <summary>
/// Measures where the app icons and the system tray sit on a taskbar, using UI Automation on the
/// XAML taskbar (the legacy child windows no longer track the icons). All calls must come from
/// the same background (MTA) thread; they block if explorer is busy.
/// </summary>
internal sealed class TaskbarLayoutReader
{
    private IUIAutomation? _uia;
    private IUIAutomationCacheRequest? _request;
    private IUIAutomationElement? _held; // live handle on the icon strip, for the cheap probe

    private enum Where { Outside, InFrame, InRepeater }

    private sealed class Scan
    {
        public readonly List<(int Left, int Right, bool IsTask)> AppItems = new();
        public RectI Tray;
        public IUIAutomationElement? Repeater;
        public RectI RepeaterRect;
        public int TaskbarWidth;
    }

    /// <summary>True when the cheap probe is available.</summary>
    public bool CanProbe => _held is not null;

    /// <summary>
    /// The icon strip's left edge and width (screen pixels) as seen by the last full read, taken
    /// from the same snapshot as the layout so the two always agree, even mid-animation.
    /// </summary>
    public (int Left, int Width)? StripAtLastRead { get; private set; }

    public void Invalidate()
    {
        _held = null;
        StripAtLastRead = null;
    }

    /// <summary>
    /// Full measurement (about 10 ms of explorer CPU). Returns null when the taskbar cannot be
    /// measured or the result is not plausible; callers must then leave the taskbar alone.
    /// </summary>
    public TaskbarLayout? Read(TaskbarWindow taskbar, RectI window)
    {
        try
        {
            EnsureUia();
            var scan = new Scan { TaskbarWidth = window.Width };

            foreach (nint site in taskbar.InputSites)
            {
                var root = _uia!.ElementFromHandleBuildCache(site, _request!);
                Visit(root, 0, Where.Outside, scan);
            }

            _held = scan.Repeater;
            StripAtLastRead = scan.Repeater is not null && !scan.RepeaterRect.IsEmpty
                ? (scan.RepeaterRect.Left, scan.RepeaterRect.Width)
                : null;

            var segments = new List<Segment>();

            // Group the app-side items into runs; a gap wider than the taskbar is tall starts a new run.
            int gapLimit = Math.Max(window.Height, 24);
            var items = scan.AppItems.OrderBy(i => i.Left).ToList();
            int idx = 0;
            while (idx < items.Count)
            {
                int left = items[idx].Left, right = items[idx].Right;
                bool hasTask = items[idx].IsTask;
                idx++;
                while (idx < items.Count && items[idx].Left - right <= gapLimit)
                {
                    right = Math.Max(right, items[idx].Right);
                    hasTask |= items[idx].IsTask;
                    idx++;
                }
                segments.Add(new Segment(hasTask ? SegmentKind.Apps : SegmentKind.Other,
                                         left - window.Left, right - window.Left));
            }

            // At rest the task buttons sit side by side, so they form one run. Several runs mean
            // the taskbar is flying its icons somewhere (switching alignment): treat them as one
            // group, from the first icon to the last, so the pill wraps all of them in flight.
            var appRuns = segments.Where(s => s.Kind == SegmentKind.Apps).ToList();
            bool spread = appRuns.Count > 1;
            if (spread)
            {
                int hullLeft = appRuns.Min(s => s.Left), hullRight = appRuns.Max(s => s.Right);
                segments.RemoveAll(s => s.Left >= hullLeft && s.Right <= hullRight);
                segments.Add(new Segment(SegmentKind.Apps, hullLeft, hullRight));
            }

            RectI tray = scan.Tray;
            if (tray.IsEmpty && taskbar.TrayNotify != 0 && Win32.IsWindowVisible(taskbar.TrayNotify))
                tray = Win32.WindowRect(taskbar.TrayNotify) ?? default;
            if (!tray.IsEmpty && tray.Width < window.Width)
                segments.Add(new Segment(SegmentKind.Tray, tray.Left - window.Left, tray.Right - window.Left));

            // Plausibility: there must be an apps run of sensible size inside the taskbar.
            var apps = segments.Where(s => s.Kind == SegmentKind.Apps).ToList();
            if (apps.Count == 0) return null;
            foreach (var s in segments)
            {
                if (s.Width <= 8 || s.Left < -1 || s.Right > window.Width + 1) return null;
            }
            if (apps.Sum(s => s.Width) >= window.Width) return null;

            return new TaskbarLayout(segments.OrderBy(s => s.Left).ToList(), spread);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException
                                       or UnauthorizedAccessException or TimeoutException)
        {
            Log.Write($"layout read failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            _held = null;
            return null;
        }
    }

    /// <summary>
    /// Cheap change detector (about 0.2 ms): the icon strip's current left edge and width in
    /// screen pixels, or null when unavailable.
    /// </summary>
    public (int Left, int Width)? Probe()
    {
        if (_held is null) return null;
        try
        {
            var r = ToRect(_held.GetCurrentPropertyValue(UiaIds.BoundingRectangle));
            if (r.IsEmpty)
            {
                _held = null;
                return null;
            }
            return (r.Left, r.Width);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException)
        {
            _held = null;
            return null;
        }
    }

    private void EnsureUia()
    {
        if (_uia is not null && _request is not null) return;
        _uia = UiaIds.Create();
        _request = _uia.CreateCacheRequest();
        _request.AddProperty(UiaIds.BoundingRectangle);
        _request.AddProperty(UiaIds.AutomationId);
        _request.AddProperty(UiaIds.ClassName);
        _request.put_TreeScope(UiaIds.TreeScopeSubtree);
        // The icon strip is a non-control element, so it only exists in the raw view.
        _request.put_TreeFilter(_uia.get_RawViewCondition());
        _request.put_AutomationElementMode(UiaIds.ElementModeFull);
    }

    private static void Visit(IUIAutomationElement element, int depth, Where where, Scan scan)
    {
        string cls = element.GetCachedPropertyValue(UiaIds.ClassName) as string ?? "";
        string id = element.GetCachedPropertyValue(UiaIds.AutomationId) as string ?? "";
        RectI rect = ToRect(element.GetCachedPropertyValue(UiaIds.BoundingRectangle));

        switch (where)
        {
            case Where.Outside:
                if (cls.StartsWith("SystemTray.", StringComparison.Ordinal))
                {
                    if (!rect.IsEmpty) scan.Tray = RectI.Union(scan.Tray, rect);
                    return;
                }
                if (id == "TaskbarFrame" || cls.StartsWith("Taskbar.TaskbarFrame", StringComparison.Ordinal))
                {
                    ForEachChild(element, c => Visit(c, depth + 1, Where.InFrame, scan));
                    return;
                }
                if (depth < 3) ForEachChild(element, c => Visit(c, depth + 1, Where.Outside, scan));
                return;

            case Where.InFrame:
                if (id == "TaskbarFrameRepeater")
                {
                    scan.Repeater = element;
                    scan.RepeaterRect = rect;
                    ForEachChild(element, c => Visit(c, depth + 1, Where.InRepeater, scan));
                    return;
                }
                AddAppItem(rect, cls, id, scan);
                return;

            case Where.InRepeater:
                AddAppItem(rect, cls, id, scan);
                return;
        }
    }

    private static void AddAppItem(RectI rect, string cls, string id, Scan scan)
    {
        if (rect.IsEmpty) return;
        if (rect.Width >= scan.TaskbarWidth * 0.9) return; // a full-width container, not an item
        bool isTask = id == "StartButton"
                      || cls.StartsWith("Taskbar.TaskListButton", StringComparison.Ordinal);
        scan.AppItems.Add((rect.Left, rect.Right, isTask));
    }

    private static void ForEachChild(IUIAutomationElement element, Action<IUIAutomationElement> action)
    {
        var children = element.GetCachedChildren();
        if (children is null) return;
        int count = children.get_Length();
        for (int i = 0; i < count; i++) action(children.GetElement(i));
    }

    /// <summary>UIA returns {left, top, width, height} in physical screen pixels.</summary>
    private static RectI ToRect(object? value)
    {
        if (value is not double[] { Length: 4 } r) return default;
        if (double.IsNaN(r[0]) || double.IsInfinity(r[0]) || double.IsInfinity(r[2])
            || double.IsNaN(r[2]) || r[2] <= 0 || r[3] <= 0)
            return default;
        int left = (int)Math.Round(r[0]), top = (int)Math.Round(r[1]);
        return new RectI(left, top, (int)Math.Round(r[0] + r[2]), (int)Math.Round(r[1] + r[3]));
    }
}
