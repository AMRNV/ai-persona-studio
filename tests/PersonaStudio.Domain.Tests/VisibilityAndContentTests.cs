using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Money;

namespace PersonaStudio.Domain.Tests;

public class SoftRuleSchedulerTests
{
    private static readonly Character June = Character.Create("June", 34, "UTC", PersonaMode.Teasing);

    [Fact]
    public void Hard_rules_are_never_relaxed()
    {
        var rule = June.AddVisibilityRule("face", RuleStrictness.Hard, 0);
        var random = new Random(1);
        Assert.All(Enumerable.Range(0, 1000), i => Assert.False(SoftRuleScheduler.ShouldRelax(rule, i, 0, random)));
    }

    [Fact]
    public void A_hard_rule_cannot_have_a_frequency() =>
        Assert.Throws<DomainRuleException>(() => June.AddVisibilityRule("face", RuleStrictness.Hard, 0.05));

    [Fact]
    public void Soft_rules_converge_on_the_target_frequency_with_irregular_timing()
    {
        var rule = June.AddVisibilityRule("legs above knee", RuleStrictness.Soft, 0.05);
        var random = new Random(42);
        var shown = 0;
        var gaps = new List<int>();
        var lastShown = -1;

        const int posts = 20_000;
        for (var i = 0; i < posts; i++)
        {
            if (SoftRuleScheduler.ShouldRelax(rule, i, shown, random))
            {
                shown++;
                if (lastShown >= 0)
                {
                    gaps.Add(i - lastShown);
                }

                lastShown = i;
            }
        }

        var frequency = (double)shown / posts;
        Assert.InRange(frequency, 0.045, 0.055);

        // Not a fixed rhythm like "every 20th post".
        Assert.True(gaps.Distinct().Count() > 10);
    }
}

public class ContentItemTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Instagram_content_must_be_sfw() =>
        Assert.Throws<DomainRuleException>(() => ContentItem.Plan(Guid.NewGuid(), "GymMirrorSelfie", Platform.Instagram, ContentRating.Nsfw, Now));

    [Fact]
    public void Content_follows_plan_generate_review_approve_schedule_publish()
    {
        var item = ContentItem.Plan(Guid.NewGuid(), "PpvSet8", Platform.Fanvue, ContentRating.Nsfw, Now, 12m);
        item.StartGenerating();
        item.SubmitForReview();
        item.Approve("operator", Now);
        item.Schedule(Now.AddDays(1));
        item.MarkPublished();

        Assert.Equal(ContentState.Published, item.State);
        Assert.Equal("operator", item.ApprovedBy);
    }

    [Fact]
    public void Content_cannot_skip_approval()
    {
        var item = ContentItem.Plan(Guid.NewGuid(), "GymMirrorSelfie", Platform.Fanvue, ContentRating.Sfw, Now);
        item.StartGenerating();
        item.SubmitForReview();
        Assert.Throws<DomainRuleException>(() => item.Schedule(Now));
    }

    [Fact]
    public void Instagram_item_classified_nsfw_is_rejected()
    {
        var item = ContentItem.Plan(Guid.NewGuid(), "BeachCasual", Platform.Instagram, ContentRating.Sfw, Now);
        item.StartGenerating();
        item.SubmitForReview();
        item.ReRateAsNsfw();

        Assert.Equal(ContentRating.Nsfw, item.Rating);
        Assert.Equal(ContentState.Rejected, item.State);
    }
}

public class TransactionTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Usd_amounts_are_converted_to_cad_at_the_stored_rate()
    {
        var t = Transaction.Record(Guid.NewGuid(), Guid.NewGuid(), TransactionKind.PayPerView, 10m, "usd", 1.37m, Now);
        Assert.Equal("USD", t.Currency);
        Assert.Equal(13.70m, t.AmountCad);
    }

    [Fact]
    public void Refunds_are_negative()
    {
        var t = Transaction.Record(Guid.NewGuid(), Guid.NewGuid(), TransactionKind.Refund, 10m, "CAD", 1m, Now);
        Assert.Equal(-10m, t.AmountCad);
    }

    [Fact]
    public void Removing_fan_identity_keeps_the_amount_for_tax_records()
    {
        var t = Transaction.Record(Guid.NewGuid(), Guid.NewGuid(), TransactionKind.Subscription, 9.99m, "CAD", 1m, Now);
        var token = Guid.NewGuid();
        t.RemoveFanIdentity(token);

        Assert.Null(t.PersonId);
        Assert.Equal(token, t.AnonymisedToken);
        Assert.Equal(9.99m, t.AmountCad);
        Assert.False(t.CountsTowardFanSpend);
    }
}
