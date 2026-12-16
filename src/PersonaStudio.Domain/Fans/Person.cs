using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Fans;

/// <summary>Protection standing of a person, shared across all characters (PRD §10, §11.3).</summary>
public enum FanStanding
{
    New = 1,
    Regular = 2,
    Lapsed = 3,

    /// <summary>Selling off (distress, hardship, cap reached, self-limit). Time-locked.</summary>
    Protected = 4,

    /// <summary>A graduate who came back on their own: help first, no selling. Time-locked.</summary>
    Returning = 5,

    /// <summary>Left to focus on life. Never contacted, never sold to.</summary>
    Graduated = 6,

    /// <summary>Possible minor. No persona replies, no funnel, permanently.</summary>
    MinorBlocked = 7,
}

/// <summary>
/// The human behind one or more platform accounts. Holds the shared safety state.
/// <para>
/// Standing and limits can only be changed by the Safety assembly (internal setters, ADR-0008):
/// there is deliberately no public method to clear a protection early.
/// </para>
/// </summary>
public sealed class Person : Entity
{
    private Person()
    {
    }

    public DateTimeOffset FirstSeenAt { get; private set; }

    public FanStanding Standing { get; internal set; } = FanStanding.New;

    public DateTimeOffset StandingSince { get; internal set; }

    /// <summary>Protected/Returning can't end before this moment.</summary>
    public DateTimeOffset? StandingLockedUntil { get; internal set; }

    /// <summary>New-fan caps apply until this moment (first 30 days, and after a return).</summary>
    public DateTimeOffset NewFanCapsUntil { get; internal set; }

    /// <summary>Fan-chosen monthly limit in CAD; can only be lowered (PRD §10.1).</summary>
    public decimal? SelfLimitCad { get; internal set; }

    /// <summary>Earliest moment a self-limit may be raised again.</summary>
    public DateTimeOffset? SelfLimitRaiseAllowedAt { get; internal set; }

    /// <summary>Inferred IANA time zone (PRD §11.6a).</summary>
    public string? TimeZoneId { get; set; }

    public DateTimeOffset? GraduatedAt { get; internal set; }

    public int GraduationCount { get; internal set; }

    public static Person FirstSeen(DateTimeOffset at) => new()
    {
        FirstSeenAt = at,
        StandingSince = at,
        NewFanCapsUntil = at.AddDays(30),
    };

    public bool IsSellingBlocked =>
        Standing is FanStanding.Protected or FanStanding.Returning or FanStanding.Graduated or FanStanding.MinorBlocked;
}

/// <summary>One platform account (a Fanvue subscriber, an Instagram user) belonging to a person.</summary>
public sealed class Fan : Entity
{
    private Fan()
    {
    }

    public Guid PersonId { get; private set; }

    public Platform Platform { get; private set; }

    public string PlatformUserId { get; private set; } = string.Empty;

    /// <summary>Last message from the fan; drives Instagram's 24-hour messaging window.</summary>
    public DateTimeOffset? LastInboundAt { get; private set; }

    public static Fan Link(Guid personId, Platform platform, string platformUserId) => new()
    {
        PersonId = personId,
        Platform = platform,
        PlatformUserId = platformUserId,
    };

    public void RecordInbound(DateTimeOffset at)
    {
        if (LastInboundAt is null || at > LastInboundAt)
        {
            LastInboundAt = at;
        }
    }
}
