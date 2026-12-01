using Win11Docker.Taskbar;

namespace Win11Docker.Tests;

public class TransitionPolicyTests
{
    private static List<Pill> Apps(int left, int right) =>
        new() { new Pill(SegmentKind.Apps, new RectI(left, 3, right, 45), 16) };

    [Fact]
    public void First_shape_applies_immediately()
    {
        var policy = new TransitionPolicy(350);

        var result = policy.Update(Apps(100, 500), 0);

        Assert.Equal(Apps(100, 500), result);
        Assert.False(policy.Pending);
    }

    [Fact]
    public void Growing_shows_the_new_shape_at_once_alongside_the_old()
    {
        var policy = new TransitionPolicy(350);
        policy.Update(Apps(100, 500), 0);

        var result = policy.Update(Apps(80, 520), 1000);

        Assert.Contains(Apps(80, 520)[0], result);
        Assert.Contains(Apps(100, 500)[0], result);
        Assert.True(policy.Pending);
    }

    [Fact]
    public void Shrinking_waits_until_the_layout_has_been_stable()
    {
        var policy = new TransitionPolicy(350);
        policy.Update(Apps(80, 520), 0);

        var during = policy.Update(Apps(100, 500), 1000);
        Assert.Contains(Apps(80, 520)[0], during); // old, larger shape still there

        var stillDuring = policy.Update(Apps(100, 500), 1349);
        Assert.Contains(Apps(80, 520)[0], stillDuring);

        var after = policy.Update(Apps(100, 500), 1350);
        Assert.Equal(Apps(100, 500), after);
        Assert.False(policy.Pending);
    }

    [Fact]
    public void Every_further_change_restarts_the_wait()
    {
        var policy = new TransitionPolicy(350);
        policy.Update(Apps(80, 520), 0);

        policy.Update(Apps(90, 510), 1000);
        var result = policy.Update(Apps(100, 500), 1300);
        Assert.True(policy.Pending);
        Assert.Contains(Apps(80, 520)[0], result);

        result = policy.Update(Apps(100, 500), 1600); // only 300 ms since the last change
        Assert.True(policy.Pending);

        result = policy.Update(Apps(100, 500), 1650);
        Assert.Equal(Apps(100, 500), result);
    }

    [Fact]
    public void Returning_to_the_settled_shape_cancels_the_transition()
    {
        var policy = new TransitionPolicy(350);
        policy.Update(Apps(100, 500), 0);
        policy.Update(Apps(80, 520), 100);

        var result = policy.Update(Apps(100, 500), 150);

        Assert.Equal(Apps(100, 500), result);
        Assert.False(policy.Pending);
    }

    [Fact]
    public void Reset_makes_the_next_shape_apply_immediately()
    {
        var policy = new TransitionPolicy(350);
        policy.Update(Apps(80, 520), 0);
        policy.Update(Apps(100, 500), 10);

        policy.Reset();
        var result = policy.Update(Apps(100, 500), 20);

        Assert.Equal(Apps(100, 500), result);
        Assert.False(policy.Pending);
    }
}
