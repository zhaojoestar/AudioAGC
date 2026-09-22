using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class SessionActivityTrackerTests
{
    private static KeyValuePair<string, bool> S(string id, bool active) => new(id, active);

    [Fact]
    public void FirstSnapshot_IsBaselineOnly()
    {
        var t = new SessionActivityTracker();
        Assert.False(t.Observe(new[] { S("a", true), S("b", true) }));
    }

    [Fact]
    public void NewActiveSession_TriggersBoundary()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.True(t.Observe(new[] { S("a", true), S("b", true) }));
    }

    [Fact]
    public void InactiveToActive_TriggersBoundary()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", false) });
        Assert.True(t.Observe(new[] { S("a", true) }));
    }

    [Fact]
    public void ActiveToInactive_DoesNotTrigger()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.False(t.Observe(new[] { S("a", false) }));
    }

    [Fact]
    public void NewInactiveSession_DoesNotTrigger()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.False(t.Observe(new[] { S("a", true), S("b", false) }));
    }

    [Fact]
    public void RemovedThenReaddedActive_TriggersAgain()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        t.Observe(System.Linq.Enumerable.Empty<KeyValuePair<string, bool>>());
        Assert.True(t.Observe(new[] { S("a", true) }));   // 重新出现的 Active 视为新起播
    }
}
