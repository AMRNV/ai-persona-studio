using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Characters;

public enum BodyMarkType
{
    Tattoo = 1,
    Piercing = 2,
    Birthmark = 3,
    Scar = 4,
    Freckle = 5,
    Implant = 6,
}

public enum BodySide
{
    Left = 1,
    Right = 2,
    Center = 3,
}

/// <summary>A dated snapshot of a character's canon look (PRD §6.3).</summary>
public sealed class AppearanceVersion : Entity
{
    private readonly List<BodyMark> _bodyMarks = [];

    private AppearanceVersion()
    {
    }

    internal AppearanceVersion(Guid characterId, DateOnly effectiveFrom, string description)
    {
        CharacterId = characterId;
        EffectiveFrom = effectiveFrom;
        Description = description;
    }

    public Guid CharacterId { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>Traits that never change in this version: eye colour, skin tone, height…</summary>
    public List<string> FixedTraits { get; private set; } = [];

    /// <summary>Per mutable trait (e.g. "hair colour"), the allowed values (PRD §6.3).</summary>
    public Dictionary<string, List<string>> MutableTraitRules { get; private set; } = [];

    /// <summary>Registered LoRA identifiers used for this version (ADR-0005).</summary>
    public List<string> LoraIds { get; private set; } = [];

    public IReadOnlyList<BodyMark> BodyMarks => _bodyMarks;

    public BodyMark AddBodyMark(BodyMarkType type, string location, BodySide side, string description)
    {
        var mark = new BodyMark(Id, type, location, side, description);
        _bodyMarks.Add(mark);
        return mark;
    }

    public void AllowMutableValues(string trait, params string[] values) =>
        MutableTraitRules[trait] = [.. values];

    public bool IsAllowed(string trait, string value) =>
        MutableTraitRules.TryGetValue(trait, out var allowed)
        && allowed.Contains(value, StringComparer.OrdinalIgnoreCase);
}

public sealed class BodyMark : Entity
{
    private BodyMark()
    {
    }

    internal BodyMark(Guid appearanceVersionId, BodyMarkType type, string location, BodySide side, string description)
    {
        AppearanceVersionId = appearanceVersionId;
        Type = type;
        Location = location;
        Side = side;
        Description = description;
    }

    public Guid AppearanceVersionId { get; private set; }

    public BodyMarkType Type { get; private set; }

    public string Location { get; private set; } = string.Empty;

    /// <summary>Side matters: image models often mirror tattoos onto the wrong arm.</summary>
    public BodySide Side { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>Storage key of the reference crop used for inpainting.</summary>
    public string? ReferenceImageKey { get; set; }

    /// <summary>Prompt fragment, e.g. "fine-line mountain tattoo on the inside of the right forearm".</summary>
    public string ToPromptFragment() =>
        $"{Description} on the {Side.ToString().ToLowerInvariant()} {Location}".Trim();
}
