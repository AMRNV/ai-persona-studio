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

    /// <summary>Registered LoRA keys used for this version (ADR-0005). Must be in the model registry.</summary>
    public List<string> LoraIds { get; private set; } = [];

    /// <summary>Registered base model key (SDXL-family, commercially licensed; ADR-0005).</summary>
    public string? BaseModelKey { get; private set; }

    public IReadOnlyList<BodyMark> BodyMarks => _bodyMarks;

    public BodyMark AddBodyMark(BodyMarkType type, string location, BodySide side, string description)
    {
        var mark = new BodyMark(Id, type, location, side, description);
        _bodyMarks.Add(mark);
        return mark;
    }

    public void AllowMutableValues(string trait, params string[] values)
    {
        if (string.IsNullOrWhiteSpace(trait))
        {
            throw new DomainRuleException("A mutable trait needs a name.");
        }

        var cleaned = Niches.Niche.Clean(values);
        if (cleaned.Count == 0)
        {
            MutableTraitRules.Remove(trait.Trim());
            return;
        }

        MutableTraitRules[trait.Trim()] = cleaned;
    }

    public void SetDescription(string description) => Description = description.Trim();

    public void SetFixedTraits(IEnumerable<string> traits) => FixedTraits = Niches.Niche.Clean(traits);

    public void SetModels(string? baseModelKey, IEnumerable<string> loraKeys)
    {
        BaseModelKey = string.IsNullOrWhiteSpace(baseModelKey) ? null : baseModelKey.Trim();
        LoraIds = Niches.Niche.Clean(loraKeys);
    }

    public void RemoveBodyMark(Guid bodyMarkId) => _bodyMarks.RemoveAll(m => m.Id == bodyMarkId);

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

    /// <summary>
    /// Reference crop used for inpainting. Must be a registered <see cref="Library.ReferenceImage"/>
    /// (engine-generated or attested synthetic; safety layer 4).
    /// </summary>
    public Guid? ReferenceImageId { get; private set; }

    public void AttachReference(Library.ReferenceImage reference, Guid characterId)
    {
        if (reference.CharacterId != characterId)
        {
            throw new DomainRuleException("A body mark can only use a reference image of the same character.");
        }

        ReferenceImageId = reference.Id;
    }

    /// <summary>Prompt fragment, e.g. "fine-line mountain tattoo on the inside of the right forearm".</summary>
    public string ToPromptFragment() =>
        $"{Description} on the {Side.ToString().ToLowerInvariant()} {Location}".Trim();
}
