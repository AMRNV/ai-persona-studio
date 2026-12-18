using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Niches;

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
    private readonly List<CharacterNiche> _niches = [];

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

    public string ShortBio { get; private set; } = string.Empty;

    public string Backstory { get; private set; } = string.Empty;

    public string Occupation { get; private set; } = string.Empty;

    /// <summary>Fictional or vague (PRD §6.1).</summary>
    public string HomeCity { get; private set; } = string.Empty;

    /// <summary>Speech style: example lines, words she uses and never uses, typing quirks (PRD §6.2).</summary>
    public VoiceProfile Voice { get; private set; } = new();

    public List<string> Interests { get; private set; } = [];

    /// <summary>Topics she never touches, beyond the global safety rules.</summary>
    public List<string> PersonaLimits { get; private set; } = [];

    /// <summary>Archetype dimension name → value, e.g. "Age band" → "30s" (PRD §6.11).</summary>
    public Dictionary<string, string> Dimensions { get; private set; } = [];

    public IReadOnlyList<CharacterNiche> Niches => _niches;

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

    public void UpdateIdentity(string displayName, int canonAge, string timeZoneId, PersonaMode personaMode)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new DomainRuleException("A character needs a display name.");
        }

        if (canonAge < MinimumCanonAge)
        {
            throw new DomainRuleException($"Canon age must be at least {MinimumCanonAge}.");
        }

        DisplayName = displayName.Trim();
        CanonAge = canonAge;
        TimeZoneId = timeZoneId.Trim();
        PersonaMode = personaMode;
    }

    public void UpdateProfile(string shortBio, string backstory, string occupation, string homeCity, IEnumerable<string> interests, IEnumerable<string> personaLimits)
    {
        ShortBio = shortBio.Trim();
        Backstory = backstory.Trim();
        Occupation = occupation.Trim();
        HomeCity = homeCity.Trim();
        Interests = Niche.Clean(interests);
        PersonaLimits = Niche.Clean(personaLimits);
    }

    public void UpdateVoice(VoiceProfile voice) => Voice = voice.Cleaned();

    /// <summary>Sets an archetype dimension; the value must be one the dimension defines.</summary>
    public void SetDimension(ArchetypeDimension dimension, string value)
    {
        if (!dimension.Allows(value))
        {
            throw new DomainRuleException($"\"{value}\" isn't a value of {dimension.Name}.");
        }

        Dimensions[dimension.Name] = dimension.Values.First(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
    }

    public void ClearDimension(string dimensionName) => Dimensions.Remove(dimensionName);

    /// <summary>Adds a niche. Only niches that passed the safety gate can be used (PRD §6.11).</summary>
    public CharacterNiche AddNiche(Niche niche, int weight)
    {
        if (!niche.IsUsable)
        {
            throw new DomainRuleException($"Niche \"{niche.Name}\" hasn't passed the safety review.");
        }

        if (_niches.Any(n => n.NicheId == niche.Id))
        {
            throw new DomainRuleException("The character already has that niche.");
        }

        var link = new CharacterNiche(Id, niche.Id, weight);
        _niches.Add(link);
        return link;
    }

    public void RemoveNiche(Guid nicheId) => _niches.RemoveAll(n => n.NicheId == nicheId);

    public void RemoveVisibilityRule(Guid ruleId) => _visibilityRules.RemoveAll(r => r.Id == ruleId);

    public void RemoveTraitTrack(Guid trackId) => _traitTracks.RemoveAll(t => t.Id == trackId);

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

/// <summary>How a character talks (PRD §6.2). Stored as JSON.</summary>
public sealed class VoiceProfile
{
    public List<string> ExampleLines { get; set; } = [];

    public List<string> WordsUsed { get; set; } = [];

    public List<string> WordsNever { get; set; } = [];

    /// <summary>E.g. "all lowercase", "says lol a lot", "no punctuation".</summary>
    public List<string> TypingQuirks { get; set; } = [];

    public VoiceProfile Cleaned() => new()
    {
        ExampleLines = Niche.Clean(ExampleLines),
        WordsUsed = Niche.Clean(WordsUsed),
        WordsNever = Niche.Clean(WordsNever),
        TypingQuirks = Niche.Clean(TypingQuirks),
    };
}
