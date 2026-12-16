using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Characters;

public enum PersonaMode
{
    Supportive = 1,
    Teasing = 2,
    Domme = 3,
    Shy = 4,
    Bratty = 5,
    Nurturing = 6,
}

public enum CharacterStatus
{
    Draft = 1,
    Active = 2,
    Retiring = 3,
    Retired = 4,
}

/// <summary>
/// A fictional adult persona (PRD §6). Profiles are private business data and never committed to the repo.
/// </summary>
public sealed class Character : Entity
{
    /// <summary>PRD §3.4: canon age is at least 21.</summary>
    public const int MinimumCanonAge = 21;

    private readonly List<AppearanceVersion> _appearanceVersions = [];
    private readonly List<TraitTrack> _traitTracks = [];
    private readonly List<VisibilityRule> _visibilityRules = [];

    private Character()
    {
    }

    public string DisplayName { get; private set; } = string.Empty;

    public int CanonAge { get; private set; }

    /// <summary>IANA time zone, e.g. "America/Edmonton". Drives posting times and "sleep hours".</summary>
    public string TimeZoneId { get; private set; } = "UTC";

    public PersonaMode PersonaMode { get; private set; }

    public CharacterStatus Status { get; private set; } = CharacterStatus.Draft;

    /// <summary>Open key/value attributes so new profile fields need no migration (PRD §6.1).</summary>
    public Dictionary<string, string> CustomAttributes { get; private set; } = [];

    /// <summary>Personality sliders 0–10, e.g. warmth, dominance, sarcasm (PRD §6.2).</summary>
    public Dictionary<string, int> Personality { get; private set; } = [];

    public IReadOnlyList<AppearanceVersion> AppearanceVersions => _appearanceVersions;

    public IReadOnlyList<TraitTrack> TraitTracks => _traitTracks;

    public IReadOnlyList<VisibilityRule> VisibilityRules => _visibilityRules;

    public static Character Create(string displayName, int canonAge, string timeZoneId, PersonaMode personaMode)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new DomainRuleException("A character needs a display name.");
        }

        if (canonAge < MinimumCanonAge)
        {
            throw new DomainRuleException($"Canon age must be at least {MinimumCanonAge}.");
        }

        return new Character
        {
            DisplayName = displayName.Trim(),
            CanonAge = canonAge,
            TimeZoneId = timeZoneId,
            PersonaMode = personaMode,
        };
    }

    public void SetPersonalityTrait(string trait, int value)
    {
        if (value is < 0 or > 10)
        {
            throw new DomainRuleException("Personality sliders range from 0 to 10.");
        }

        Personality[trait] = value;
    }

    public AppearanceVersion AddAppearanceVersion(DateOnly effectiveFrom, string description)
    {
        if (_appearanceVersions.Any(v => v.EffectiveFrom == effectiveFrom))
        {
            throw new DomainRuleException("An appearance version already starts on that date.");
        }

        var version = new AppearanceVersion(Id, effectiveFrom, description);
        _appearanceVersions.Add(version);
        return version;
    }

    /// <summary>The canon look on a given date: the latest version that started on or before it (PRD §6.3).</summary>
    public AppearanceVersion? AppearanceOn(DateOnly date) =>
        _appearanceVersions
            .Where(v => v.EffectiveFrom <= date)
            .OrderByDescending(v => v.EffectiveFrom)
            .FirstOrDefault();

    public TraitTrack AddTraitTrack(string traitName, string unit, decimal baseValue)
    {
        var track = new TraitTrack(Id, traitName, unit, baseValue);
        _traitTracks.Add(track);
        return track;
    }

    public VisibilityRule AddVisibilityRule(string subject, RuleStrictness strictness, double targetFrequency)
    {
        var rule = new VisibilityRule(Id, subject, strictness, targetFrequency);
        _visibilityRules.Add(rule);
        return rule;
    }

    public void Activate()
    {
        if (Status != CharacterStatus.Draft)
        {
            throw new DomainRuleException("Only draft characters can be activated.");
        }

        if (_appearanceVersions.Count == 0)
        {
            throw new DomainRuleException("A character needs at least one appearance version before going live.");
        }

        Status = CharacterStatus.Active;
    }

    /// <summary>PRD §6.15: retirement stops publishing and selling; fans are never auto-transferred.</summary>
    public void BeginRetirement()
    {
        if (Status != CharacterStatus.Active)
        {
            throw new DomainRuleException("Only active characters can be retired.");
        }

        Status = CharacterStatus.Retiring;
    }

    public void CompleteRetirement()
    {
        if (Status != CharacterStatus.Retiring)
        {
            throw new DomainRuleException("Retirement must be started first.");
        }

        Status = CharacterStatus.Retired;
    }

    public bool CanPublishOrSell => Status == CharacterStatus.Active;
}
