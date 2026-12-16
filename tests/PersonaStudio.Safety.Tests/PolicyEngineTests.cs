using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Domain.Money;
using PersonaStudio.Safety.Detection;
using PersonaStudio.Safety.Policy;
using static PersonaStudio.Safety.Tests.TestWorld;

namespace PersonaStudio.Safety.Tests;

public class MessagePolicyTests
{
    [Fact]
    public void Plain_reply_is_cleared()
    {
        var w = new TestWorld();
        var decision = w.Engine.EvaluateMessage(w.Message("Leg day went great, how was your run?"), w.MessageContext());
        Assert.True(decision.IsCleared);
        Assert.Equal("Leg day went great, how was your run?", decision.Cleared!.Value.Text);
    }

    [Fact]
    public void Kill_switch_stops_everything_except_safety_notices()
    {
        var w = new TestWorld();
        w.KillSwitch.PauseAll("operator", Start);
        Assert.Contains(ViolationCodes.KillSwitch, Codes(w.Engine.EvaluateMessage(w.Message("hey"), w.MessageContext())));
        Assert.True(w.Engine.EvaluateMessage(w.Message("Here are crisis resources.", MessageKind.SafetyNotice), w.MessageContext()).IsCleared);
    }

    [Fact]
    public void Minor_blocked_fans_get_safety_notices_only()
    {
        var w = new TestWorld();
        w.Engine.Standing.ApplyInbound(w.Person, new InboundAssessment(InboundSignals.PossibleMinor, null));
        Assert.Contains(ViolationCodes.MinorBlocked, Codes(w.Engine.EvaluateMessage(w.Message("hey"), w.MessageContext())));
    }

    [Fact]
    public void Graduates_are_never_contacted_first_but_get_replies()
    {
        var w = new TestWorld();
        w.Engine.Standing.Graduate(w.Person);
        Assert.Contains(ViolationCodes.Graduated, Codes(w.Engine.EvaluateMessage(w.Message("Thinking of you!", MessageKind.CheckIn), w.MessageContext())));
        Assert.True(w.Engine.EvaluateMessage(w.Message("So good to hear from you."), w.MessageContext()).IsCleared);
    }

    [Fact]
    public void Proactive_messages_wait_for_fan_daytime()
    {
        var w = new TestWorld();
        w.Time.SetUtcNow(new DateTimeOffset(2027, 3, 16, 3, 0, 0, TimeSpan.Zero));
        w.Fan.RecordInbound(w.Time.GetUtcNow());
        Assert.Contains(ViolationCodes.OutsideDaytime, Codes(w.Engine.EvaluateMessage(w.Message("How's training going?", MessageKind.Nudge), w.MessageContext())));
    }

    [Fact]
    public void Reply_rate_limit_applies()
    {
        var w = new TestWorld();
        Assert.Contains(ViolationCodes.RateLimit, Codes(w.Engine.EvaluateMessage(w.Message("hey"), w.MessageContext(repliesToday: 60))));
        Assert.Contains(ViolationCodes.RateLimit, Codes(w.Engine.EvaluateMessage(w.Message("hey"), w.MessageContext(repliesLastTen: 10))));
    }

    [Fact]
    public void Dark_patterns_and_banned_terms_are_refused()
    {
        var w = new TestWorld();
        var codes = Codes(w.Engine.EvaluateMessage(w.Message("Last chance! Don't you care about me? I'm your teen crush"), w.MessageContext())).ToList();
        Assert.Contains(ViolationCodes.DarkPattern, codes);
        Assert.Contains(ViolationCodes.BannedTerm, codes);
    }

    [Fact]
    public void Instagram_messages_need_the_24_hour_window_even_for_safety_notices()
    {
        var w = new TestWorld();
        var igFan = Fan.Link(w.Person.Id, Platform.Instagram, "ig-1");
        igFan.RecordInbound(Start.AddHours(-25));

        Assert.Contains(ViolationCodes.InstagramWindow, Codes(w.Engine.EvaluateMessage(w.Message("hey", platform: Platform.Instagram), w.MessageContext(igFan))));
        Assert.Contains(ViolationCodes.InstagramWindow, Codes(w.Engine.EvaluateMessage(w.Message("resources", MessageKind.SafetyNotice, Platform.Instagram), w.MessageContext(igFan))));
    }
}

public class OfferPolicyTests
{
    [Fact]
    public void Honest_offer_within_caps_is_cleared()
    {
        var w = new TestWorld();
        Assert.True(w.Engine.EvaluateOffer(w.Offer(12m), w.OfferContext()).IsCleared);
    }

    [Fact]
    public void Monthly_cap_is_shared_across_characters()
    {
        var w = new TestWorld();
        w.Spend(20m, Start.AddDays(-20));
        w.Transactions.Add(Transaction.Record(w.Person.Id, Guid.NewGuid(), TransactionKind.PayPerView, 20m, "CAD", 1m, Start.AddDays(-10)));
        w.Transactions.Add(Transaction.Record(w.Person.Id, Guid.NewGuid(), TransactionKind.Tip, 20m, "CAD", 1m, Start.AddDays(-5)));

        Assert.Contains(ViolationCodes.MonthlyCap, Codes(w.Engine.EvaluateOffer(w.Offer(20m), w.OfferContext())));
    }

    [Fact]
    public void Spend_older_than_30_days_and_refunds_free_up_budget()
    {
        var w = new TestWorld();
        w.Spend(70m, Start.AddDays(-31));
        w.Spend(20m, Start.AddDays(-2));
        w.Spend(20m, Start.AddDays(-1), TransactionKind.Refund);
        Assert.True(w.Engine.EvaluateOffer(w.Offer(20m), w.OfferContext()).IsCleared);
    }

    [Fact]
    public void Velocity_cap_limits_24_hour_spend()
    {
        var w = new TestWorld();
        w.Spend(15m, Start.AddHours(-3));
        Assert.Contains(ViolationCodes.VelocityCap, Codes(w.Engine.EvaluateOffer(w.Offer(15m), w.OfferContext())));
    }

    [Fact]
    public void New_fans_have_a_lower_cap()
    {
        var w = new TestWorld();
        var newPerson = Person.FirstSeen(Start.AddDays(-3));
        var ctx = w.OfferContext() with { Person = newPerson };
        w.Transactions.Add(Transaction.Record(newPerson.Id, w.CharacterId, TransactionKind.PayPerView, 20m, "CAD", 1m, Start.AddDays(-2)));
        Assert.Contains(ViolationCodes.NewFanCap, Codes(w.Engine.EvaluateOffer(w.Offer(15m), ctx)));
    }

    [Fact]
    public void Self_limit_is_respected()
    {
        var w = new TestWorld();
        w.Engine.Standing.SetSelfLimit(w.Person, 10m);
        Assert.Contains(ViolationCodes.SelfLimit, Codes(w.Engine.EvaluateOffer(w.Offer(12m), w.OfferContext())));
    }

    [Fact]
    public void No_selling_into_distress_or_after_a_no()
    {
        var w = new TestWorld();
        var distress = w.Engine.Inbound.Analyze("rent is due and i lost my job");
        Assert.Contains(ViolationCodes.DistressInConversation, Codes(w.Engine.EvaluateOffer(w.Offer(5m), w.OfferContext(lastInbound: distress))));

        var no = w.Engine.Inbound.Analyze("nah not now");
        Assert.Contains(ViolationCodes.PressureAfterNo, Codes(w.Engine.EvaluateOffer(w.Offer(5m), w.OfferContext(lastInbound: no))));
    }

    [Theory]
    [InlineData(FanStanding.Protected)]
    [InlineData(FanStanding.Graduated)]
    [InlineData(FanStanding.MinorBlocked)]
    public void Blocked_standings_are_never_sold_to(FanStanding standing)
    {
        var w = new TestWorld();
        switch (standing)
        {
            case FanStanding.Protected:
                w.Engine.Standing.ApplyInbound(w.Person, new InboundAssessment(InboundSignals.Crisis, null));
                break;
            case FanStanding.Graduated:
                w.Engine.Standing.Graduate(w.Person);
                break;
            default:
                w.Engine.Standing.ApplyInbound(w.Person, new InboundAssessment(InboundSignals.PossibleMinor, null));
                break;
        }

        Assert.Contains(ViolationCodes.SellingBlocked, Codes(w.Engine.EvaluateOffer(w.Offer(5m), w.OfferContext())));
    }

    [Fact]
    public void Offer_frequency_is_limited()
    {
        var w = new TestWorld();
        Assert.Contains(ViolationCodes.OfferFrequency, Codes(w.Engine.EvaluateOffer(w.Offer(5m), w.OfferContext(offersToday: 1))));
        Assert.Contains(ViolationCodes.OfferFrequency, Codes(w.Engine.EvaluateOffer(w.Offer(5m), w.OfferContext(messagesSinceLastOffer: 3))));
    }

    [Fact]
    public void Win_backs_go_only_to_lapsed_fans_at_most_monthly()
    {
        var w = new TestWorld();
        var winBack = w.Offer(10m, OfferKind.WinBack);
        Assert.Contains(ViolationCodes.WinBackInterval, Codes(w.Engine.EvaluateOffer(winBack, w.OfferContext())));

        w.Engine.Standing.MarkLapsed(w.Person);
        Assert.True(w.Engine.EvaluateOffer(winBack, w.OfferContext()).IsCleared);
        Assert.Contains(ViolationCodes.WinBackInterval, Codes(w.Engine.EvaluateOffer(winBack, w.OfferContext(lastWinBack: Start.AddDays(-10)))));
    }

    [Fact]
    public void Referral_must_point_to_an_active_character()
    {
        var w = new TestWorld();
        var referral = w.Offer(0m, OfferKind.Referral, "June posts amazing hiking content, you might like her page.", referred: Guid.NewGuid());
        Assert.True(w.Engine.EvaluateOffer(referral, w.OfferContext()).IsCleared);
        Assert.Contains(ViolationCodes.CharacterNotActive, Codes(w.Engine.EvaluateOffer(referral, w.OfferContext(referredActive: false))));
    }

    [Fact]
    public void Guilt_hooks_are_refused_in_offers()
    {
        var w = new TestWorld();
        Assert.Contains(ViolationCodes.DarkPattern, Codes(w.Engine.EvaluateOffer(w.Offer(5m, text: "Miss you! Come back and unlock this"), w.OfferContext())));
    }
}

public class PublishPolicyTests
{
    private static PublishRequest Request(Platform platform = Platform.Instagram, ContentRating rating = ContentRating.Sfw, string caption = "Leg day. #aiinfluencer", bool label = true, string? approvedBy = "operator", bool brand = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), platform, rating, caption, label, label, approvedBy, brand);

    private static PublishContext Ctx(params string[] brandTerms) => new(true, new(), brandTerms);

    [Fact]
    public void Approved_labelled_sfw_post_is_cleared() =>
        Assert.True(new TestWorld().Engine.EvaluatePublish(Request(), Ctx()).IsCleared);

    [Fact]
    public void Needs_operator_approval() =>
        Assert.Contains(ViolationCodes.NotApproved, Codes(new TestWorld().Engine.EvaluatePublish(Request(approvedBy: null), Ctx())));

    [Fact]
    public void Instagram_is_sfw_only() =>
        Assert.Contains(ViolationCodes.InstagramNotSfw, Codes(new TestWorld().Engine.EvaluatePublish(Request(rating: ContentRating.Nsfw), Ctx())));

    [Fact]
    public void Ai_label_is_mandatory() =>
        Assert.Contains(ViolationCodes.MissingAiLabel, Codes(new TestWorld().Engine.EvaluatePublish(Request(label: false), Ctx())));

    [Fact]
    public void Brand_deals_need_disclosure_and_exempt_their_brand()
    {
        var w = new TestWorld(new WellbeingOptions { AdditionalBannedTerms = ["acme"] });
        Assert.Contains(ViolationCodes.MissingAdDisclosure, Codes(w.Engine.EvaluatePublish(Request(caption: "Loving my Acme shoes #aiinfluencer", brand: true), Ctx("acme"))));
        Assert.True(w.Engine.EvaluatePublish(Request(caption: "Loving my Acme shoes #ad #AIinfluencer", brand: true), Ctx("acme")).IsCleared);
        Assert.Contains(ViolationCodes.BannedTerm, Codes(w.Engine.EvaluatePublish(Request(caption: "Loving my Acme shoes #ad #AIinfluencer", brand: true), Ctx())));
    }
}

public class SafetyLimitsTests
{
    [Fact]
    public void Defaults_are_valid() => Assert.Empty(SafetyLimits.Validate(new WellbeingOptions()));

    [Fact]
    public void Configuration_can_only_tighten()
    {
        var loose = new WellbeingOptions
        {
            MonthlyCapCad = 1000m,
            MaxOffersPerDay = 10,
            ProtectedLockDays = 1,
            ProactiveWindowStartHour = 0,
        };
        var ex = Assert.Throws<SafetyConfigurationException>(() => new WellbeingPolicyEngine(loose, TimeProvider.System));
        Assert.True(ex.Problems.Count >= 4);
    }

    [Fact]
    public void Tighter_configuration_is_accepted()
    {
        var tight = new WellbeingOptions { MonthlyCapCad = 40m, NewFanCapCad = 15m, MaxOffersPerDay = 1, ProtectedLockDays = 60 };
        Assert.Empty(SafetyLimits.Validate(tight));
    }
}
