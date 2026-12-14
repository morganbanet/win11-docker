using Win11Docker.Settings;

namespace Win11Docker.Taskbar;

/// <summary>The situations the taskbar can have its own look in.</summary>
public enum TaskbarSituation
{
    Desktop,
    VisibleWindow,
    MaximisedWindow,
    StartOpen,
    SearchOpen,
    TaskViewOpen,
}

/// <summary>What is going on on screen, as far as the taskbar's look is concerned.</summary>
public readonly record struct ScreenFacts(
    bool AnyWindowVisible,
    bool AnyWindowMaximised,
    bool StartOpen,
    bool SearchOpen,
    bool TaskViewOpen);

/// <summary>Picks the look for what is on screen. Pure.</summary>
public static class AppearanceState
{
    /// <summary>
    /// The first situation that is both happening and has its own look enabled, in this order:
    /// Task View, Search, Start, maximised window, any window, desktop.
    /// </summary>
    public static (TaskbarSituation Situation, TaskbarLook Look) Resolve(AppearanceSettings s, ScreenFacts f)
    {
        if (f.TaskViewOpen && s.TaskViewOpen.Enabled) return (TaskbarSituation.TaskViewOpen, s.TaskViewOpen);
        if (f.SearchOpen && s.SearchOpen.Enabled) return (TaskbarSituation.SearchOpen, s.SearchOpen);
        if (f.StartOpen && s.StartOpen.Enabled) return (TaskbarSituation.StartOpen, s.StartOpen);
        if (f.AnyWindowMaximised && s.MaximisedWindow.Enabled) return (TaskbarSituation.MaximisedWindow, s.MaximisedWindow);
        if (f.AnyWindowVisible && s.VisibleWindow.Enabled) return (TaskbarSituation.VisibleWindow, s.VisibleWindow);
        return (TaskbarSituation.Desktop, s.Desktop);
    }
}
