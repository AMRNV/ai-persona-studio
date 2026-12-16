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
