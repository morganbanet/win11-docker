namespace Win11Docker.Taskbar;

/// <summary>
/// "Hide the tray pill until hovered": decides whether the tray pill is there. It appears as soon
/// as the pointer is over its place (or a tray menu / panel is open) and goes away a moment after
/// the pointer leaves. Pure: the caller supplies the time.
/// </summary>
public sealed class TrayPeek
{
    /// <summary>How long the pill stays after the pointer has left and nothing of the tray is open.</summary>
    public int HideDelayMs { get; set; } = 700;

    private bool _shown;
    private long _lastWanted;

    public bool Shown => _shown;

    public void Reset()
    {
        _shown = false;
        _lastWanted = 0;
    }

    /// <param name="hovered">The pointer is over where the tray pill is (or would be).</param>
    /// <param name="keepOpen">Something that belongs to the tray is open (a menu, a flyout).</param>
    public bool Update(bool hovered, bool keepOpen, long now)
    {
        if (hovered || keepOpen)
        {
            _shown = true;
            _lastWanted = now;
        }
        else if (_shown && now - _lastWanted >= HideDelayMs)
        {
            _shown = false;
        }
        return _shown;
    }
}
