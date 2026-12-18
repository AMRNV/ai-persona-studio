namespace PersonaStudio.Domain.Common;

/// <summary>Base type for aggregate roots and entities identified by a GUID.</summary>
public abstract class Entity
{
    public Guid Id { get; protected init; } = Guid.NewGuid();
}

/// <summary>Thrown when a domain rule is broken (invalid state transition, invalid value).</summary>
public sealed class DomainRuleException(string message) : Exception(message);

public enum Platform
{
    Fanvue = 1,
    Instagram = 2,
}

public enum ContentRating
{
    Sfw = 1,
    Nsfw = 2,
}

/// <summary>How explicit content may be (PRD §6.11). Anything above <see cref="SfwOnly"/> is stored as NSFW.</summary>
public enum Explicitness
{
    SfwOnly = 1,
    Implied = 2,
    Explicit = 3,
}

public static class ExplicitnessExtensions
{
    /// <summary>Fail-safe mapping to a storage rating: only SFW-only content counts as SFW (ADR-0003).</summary>
    public static ContentRating ToRating(this Explicitness explicitness) =>
        explicitness == Explicitness.SfwOnly ? ContentRating.Sfw : ContentRating.Nsfw;
}
