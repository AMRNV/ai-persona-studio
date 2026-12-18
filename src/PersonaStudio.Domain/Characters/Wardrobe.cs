using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Characters;

/// <summary>A named outfit or item ("her favourite grey hoodie"), reusable for realism (PRD §6.5).</summary>
public sealed class WardrobeItem : Entity
{
    private WardrobeItem()
    {
    }

    public Guid CharacterId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Prompt description of the outfit.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>Tags matched against recipes: gym, casual, lingerie, alt, formal…</summary>
    public List<string> Tags { get; private set; } = [];

    public Explicitness Explicitness { get; private set; } = Explicitness.SfwOnly;

    public static WardrobeItem Create(Guid characterId, string name, string description, IEnumerable<string> tags, Explicitness explicitness)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description))
        {
            throw new DomainRuleException("An outfit needs a name and a description.");
        }

        return new WardrobeItem
        {
            CharacterId = characterId,
            Name = name.Trim(),
            Description = description.Trim(),
            Tags = Niches.Niche.Clean(tags.Select(t => t.ToLowerInvariant())),
            Explicitness = explicitness,
        };
    }
}

/// <summary>A recurring place ("her bedroom: grey bedding, fairy lights, plant on the left"), PRD §6.6.</summary>
public sealed class Location : Entity
{
    private Location()
    {
    }

    public Guid CharacterId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public List<string> Tags { get; private set; } = [];

    public static Location Create(Guid characterId, string name, string description, IEnumerable<string> tags)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description))
        {
            throw new DomainRuleException("A location needs a name and a description.");
        }

        return new Location
        {
            CharacterId = characterId,
            Name = name.Trim(),
            Description = description.Trim(),
            Tags = Niches.Niche.Clean(tags.Select(t => t.ToLowerInvariant())),
        };
    }
}
