using PersonaStudio.Domain.Fans;
using PersonaStudio.Safety.Detection;

namespace PersonaStudio.Safety.Tests;

public class StandingRulesTests
{
    private static InboundAssessment Signals(InboundSignals s) => new(s, null);

    [Fact]
    public void Possible_minor_is_blocked_permanently()
    {
        var w = new TestWorld();
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.PossibleMinor));
        Assert.Equal(FanStanding.MinorBlocked, w.Person.Standing);

        w.Time.Advance(TimeSpan.FromDays(400));
        w.Engine.Standing.Refresh(w.Person);
        w.Engine.Standing.Graduate(w.Person);
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.None));
        Assert.Equal(FanStanding.MinorBlocked, w.Person.Standing);
    }

    [Fact]
    public void Distress_protects_for_30_days_and_then_releases()
    {
        var w = new TestWorld();
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.FinancialHardship));
        Assert.Equal(FanStanding.Protected, w.Person.Standing);
        Assert.True(w.Person.IsSellingBlocked);

        w.Time.Advance(TimeSpan.FromDays(29));
        w.Engine.Standing.Refresh(w.Person);
        Assert.Equal(FanStanding.Protected, w.Person.Standing);

        w.Time.Advance(TimeSpan.FromDays(1));
        w.Engine.Standing.Refresh(w.Person);
        Assert.Equal(FanStanding.Regular, w.Person.Standing);
    }

    [Fact]
    public void New_distress_extends_protection()
    {
        var w = new TestWorld();
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.Loneliness));
        w.Time.Advance(TimeSpan.FromDays(20));
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.Crisis));
        w.Time.Advance(TimeSpan.FromDays(20));
        w.Engine.Standing.Refresh(w.Person);
        Assert.Equal(FanStanding.Protected, w.Person.Standing);
    }

    [Fact]
    public void Graduate_who_returns_gets_support_first_then_new_fan_caps()
    {
        var w = new TestWorld();
        w.Engine.Standing.Graduate(w.Person);
        Assert.Equal(1, w.Person.GraduationCount);

        w.Time.Advance(TimeSpan.FromDays(90));
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.None));
        Assert.Equal(FanStanding.Returning, w.Person.Standing);
        Assert.True(w.Person.IsSellingBlocked);

        w.Time.Advance(TimeSpan.FromDays(30));
        w.Engine.Standing.Refresh(w.Person);
        Assert.Equal(FanStanding.Regular, w.Person.Standing);
        Assert.Equal(w.Time.GetUtcNow().AddDays(30), w.Person.NewFanCapsUntil);
    }

    [Fact]
    public void Self_limit_lowers_immediately_and_raises_only_after_the_wait()
    {
        var w = new TestWorld();
        Assert.True(w.Engine.Standing.SetSelfLimit(w.Person, 40m).Accepted);
        Assert.True(w.Engine.Standing.SetSelfLimit(w.Person, 20m).Accepted);
        Assert.False(w.Engine.Standing.SetSelfLimit(w.Person, 60m).Accepted);
        Assert.Equal(20m, w.Person.SelfLimitCad);

        w.Time.Advance(TimeSpan.FromDays(30));
        Assert.True(w.Engine.Standing.SetSelfLimit(w.Person, 500m).Accepted);
        Assert.Equal(75m, w.Person.SelfLimitCad); // never above the default cap
    }

    [Fact]
    public void Stop_selling_sets_limit_to_zero()
    {
        var w = new TestWorld();
        w.Engine.Standing.ApplyInbound(w.Person, Signals(InboundSignals.StopSelling));
        Assert.Equal(0m, w.Person.SelfLimitCad);
    }
}
