using PersonaStudio.Domain.Fans;
using PersonaStudio.Domain.Money;

namespace PersonaStudio.Safety.Policy;

/// <summary>
/// Hard spending caps (PRD §10.1). One budget per person across all characters; refunds reduce spend.
/// </summary>
internal static class SpendingPolicy
{
    public static IEnumerable<PolicyViolation> Check(
        Person person,
        IReadOnlyCollection<Transaction> personTransactions,
        decimal priceCad,
        WellbeingOptions options,
        DateTimeOffset now)
    {
        var counted = personTransactions.Where(t => t.PersonId == person.Id && t.CountsTowardFanSpend).ToList();
        var last30Days = counted.Where(t => t.OccurredAt > now.AddDays(-30)).Sum(t => t.AmountCad);
        var last24Hours = counted.Where(t => t.OccurredAt > now.AddHours(-24)).Sum(t => t.AmountCad);

        if (person.SelfLimitCad is { } selfLimit && last30Days + priceCad > selfLimit)
        {
            yield return new PolicyViolation(ViolationCodes.SelfLimit, $"Fan's own limit is CA${selfLimit:0.##}; 30-day spend would be CA${last30Days + priceCad:0.##}.");
        }

        if (now < person.NewFanCapsUntil && last30Days + priceCad > options.NewFanCapCad)
        {
            yield return new PolicyViolation(ViolationCodes.NewFanCap, $"New-fan cap is CA${options.NewFanCapCad:0.##}.");
        }

        if (last30Days + priceCad > options.MonthlyCapCad)
        {
            yield return new PolicyViolation(ViolationCodes.MonthlyCap, $"Monthly cap (shared across characters) is CA${options.MonthlyCapCad:0.##}.");
        }

        if (last24Hours + priceCad > options.VelocityCap24HoursCad)
        {
            yield return new PolicyViolation(ViolationCodes.VelocityCap, $"24-hour cap is CA${options.VelocityCap24HoursCad:0.##}.");
        }
    }

    /// <summary>Share of the monthly budget already used, for the one-time "you're at 50%" mention.</summary>
    public static decimal BudgetUsedFraction(Person person, IReadOnlyCollection<Transaction> personTransactions, WellbeingOptions options, DateTimeOffset now)
    {
        var cap = Math.Min(options.MonthlyCapCad, person.SelfLimitCad ?? decimal.MaxValue);
        if (now < person.NewFanCapsUntil)
        {
            cap = Math.Min(cap, options.NewFanCapCad);
        }

        if (cap <= 0)
        {
            return 1m;
        }

        var spent = personTransactions
            .Where(t => t.PersonId == person.Id && t.CountsTowardFanSpend && t.OccurredAt > now.AddDays(-30))
            .Sum(t => t.AmountCad);
        return Math.Clamp(spent / cap, 0m, 1m);
    }
}
