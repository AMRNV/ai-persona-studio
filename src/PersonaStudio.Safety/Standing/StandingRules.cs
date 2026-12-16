using PersonaStudio.Domain.Fans;
using PersonaStudio.Safety.Detection;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Safety.Standing;

public sealed record StandingChange(FanStanding From, FanStanding To, string Reason)
{
    public bool Changed => From != To;
}

/// <summary>
/// The only code allowed to change a person's protection standing (Domain grants internals to this
/// assembly only). There is deliberately no "clear protection" operation for the operator (PRD §13.4).
/// </summary>
public sealed class StandingRules(WellbeingOptions options, TimeProvider time)
{
    /// <summary>Applies standing changes triggered by an inbound message (PRD §9.1a, §10.2, §10.7).</summary>
    public StandingChange ApplyInbound(Person person, InboundAssessment assessment)
    {
        var from = person.Standing;
        var now = time.GetUtcNow();

        if (person.Standing == FanStanding.MinorBlocked)
        {
            return new StandingChange(from, from, "Minor block is permanent.");
        }

        if (assessment.Has(InboundSignals.PossibleMinor))
        {
            Set(person, FanStanding.MinorBlocked, now, lockedUntil: null);
            return new StandingChange(from, person.Standing, "Possible minor.");
        }

        if (assessment.IsDistress)
        {
            // Graduates in distress become Protected too: support is never paywalled (PRD §10.7).
            var lockUntil = now.AddDays(options.ProtectedLockDays);
            Set(person, FanStanding.Protected, now, Later(person.StandingLockedUntil, lockUntil));
            return new StandingChange(from, person.Standing, "Distress or hardship signal.");
        }

        if (assessment.Has(InboundSignals.StopSelling))
        {
            person.SelfLimitCad = 0m;
            person.SelfLimitRaiseAllowedAt = now.AddDays(options.SelfLimitRaiseWaitDays);
            return new StandingChange(from, from, "Fan asked to stop all offers (self-limit set to 0).");
        }

        if (person.Standing == FanStanding.Graduated)
        {
            ReturnFromGraduation(person);
            return new StandingChange(from, person.Standing, "Graduate came back on their own.");
        }

        if (person.Standing == FanStanding.Lapsed)
        {
            Set(person, FanStanding.Regular, now, null);
            return new StandingChange(from, person.Standing, "Lapsed fan is active again.");
        }

        return new StandingChange(from, from, "No change.");
    }

    /// <summary>Ends expired time locks. Run daily by the worker.</summary>
    public StandingChange Refresh(Person person)
    {
        var from = person.Standing;
        var now = time.GetUtcNow();

        if (person.Standing is FanStanding.Protected or FanStanding.Returning
            && person.StandingLockedUntil is { } until && now >= until)
        {
            if (person.Standing == FanStanding.Returning)
            {
                // Back to normal, starting on new-fan caps again (PRD §10.7).
                person.NewFanCapsUntil = now.AddDays(options.NewFanCapDays);
            }

            Set(person, FanStanding.Regular, now, null);
            return new StandingChange(from, person.Standing, "Protection period ended without new signals.");
        }

        if (person.Standing == FanStanding.New && now >= person.NewFanCapsUntil)
        {
            Set(person, FanStanding.Regular, now, null);
            return new StandingChange(from, person.Standing, "New-fan period ended.");
        }

        return new StandingChange(from, from, "No change.");
    }

    public StandingChange Graduate(Person person)
    {
        var from = person.Standing;
        if (person.Standing == FanStanding.MinorBlocked)
        {
            return new StandingChange(from, from, "Minor block is permanent.");
        }

        var now = time.GetUtcNow();
        person.GraduatedAt = now;
        person.GraduationCount++;
        Set(person, FanStanding.Graduated, now, null);
        return new StandingChange(from, person.Standing, "Graduated.");
    }

    public StandingChange MarkLapsed(Person person)
    {
        var from = person.Standing;
        if (person.Standing is FanStanding.Regular or FanStanding.New)
        {
            Set(person, FanStanding.Lapsed, time.GetUtcNow(), null);
        }

        return new StandingChange(from, person.Standing, "Inactive.");
    }

    /// <summary>
    /// "Set my limit to $X": lowering is immediate; raising needs the wait period and can never exceed
    /// the default monthly cap (PRD §10.1).
    /// </summary>
    public (bool Accepted, string Reason) SetSelfLimit(Person person, decimal requestedCad)
    {
        if (requestedCad < 0)
        {
            return (false, "A limit can't be negative.");
        }

        var now = time.GetUtcNow();
        var current = person.SelfLimitCad;

        if (current is null || requestedCad <= current)
        {
            person.SelfLimitCad = Math.Min(requestedCad, options.MonthlyCapCad);
            person.SelfLimitRaiseAllowedAt = now.AddDays(options.SelfLimitRaiseWaitDays);
            return (true, "Limit lowered.");
        }

        if (person.SelfLimitRaiseAllowedAt is { } allowed && now < allowed)
        {
            return (false, $"A limit can only be raised after {allowed:yyyy-MM-dd}.");
        }

        person.SelfLimitCad = Math.Min(requestedCad, options.MonthlyCapCad);
        person.SelfLimitRaiseAllowedAt = now.AddDays(options.SelfLimitRaiseWaitDays);
        return (true, "Limit raised (capped at the default monthly cap).");
    }

    private void ReturnFromGraduation(Person person)
    {
        var now = time.GetUtcNow();
        Set(person, FanStanding.Returning, now, now.AddDays(options.ReturningLockDays));
    }

    private static void Set(Person person, FanStanding standing, DateTimeOffset now, DateTimeOffset? lockedUntil)
    {
        person.Standing = standing;
        person.StandingSince = now;
        person.StandingLockedUntil = lockedUntil;
    }

    private static DateTimeOffset Later(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x > b ? x : b;
}
