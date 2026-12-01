namespace Win11Docker.Taskbar;

/// <summary>
/// Grow now, shrink late. When the target pills change, the old and the new shape are both kept
/// visible until the layout has been stable for <see cref="SettleMs"/>, so icons are never
/// clipped while the taskbar plays its own add/remove animation.
/// </summary>
public sealed class TransitionPolicy
{
    private List<Pill>? _settled;
    private List<Pill>? _target;
    private long _changedAt;

    public TransitionPolicy(int settleMs = 350) => SettleMs = settleMs;

    public int SettleMs { get; }

    /// <summary>True while an old shape is still being held alongside the new one.</summary>
    public bool Pending { get; private set; }

    /// <summary>Forget everything; the next update applies immediately (used for settings changes).</summary>
    public void Reset()
    {
        _settled = null;
        _target = null;
        Pending = false;
    }

    public IReadOnlyList<Pill> Update(IReadOnlyList<Pill> target, long nowMs)
    {
        if (_settled is null || _target is null)
        {
            _settled = target.ToList();
            _target = _settled;
            Pending = false;
            return _settled;
        }

        if (!target.SequenceEqual(_target))
        {
            _target = target.ToList();
            _changedAt = nowMs;
        }

        if (_target.SequenceEqual(_settled))
        {
            Pending = false;
            return _settled;
        }

        if (nowMs - _changedAt >= SettleMs)
        {
            _settled = _target;
            Pending = false;
            return _settled;
        }

        Pending = true;
        return _settled.Concat(_target).Distinct().ToList();
    }
}
