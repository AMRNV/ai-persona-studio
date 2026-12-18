using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Domain.Niches;

public enum NicheFocus
{
    BodyRegion = 1,
    MaterialOrClothing = 2,
    Scenario = 3,
    Dynamic = 4,
    Aesthetic = 5,
}

public enum NicheReviewState
{
    /// <summary>New or edited: can't be used until the safety gate passes it.</summary>
    Draft = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>
/// A content focus or kink, defined as data so new ones need no code (PRD §6.11). Every niche passes the
/// Safety assembly's niche gate before use; only that gate can approve one (internal setters, ADR-0008).
/// </summary>
public sealed class Niche : Entity
{
    private Niche()
    {
    }

    public string Name { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public NicheFocus Focus { get; private set; }

    /// <summary>SFW prompt vocabulary ("stockings, lace, close-up of legs").</summary>
    public List<string> VisualVocabulary { get; private set; } = [];

    public List<string> NegativeVocabulary { get; private set; } = [];

    /// <summary>Chat vocabulary and tone notes (SFW wording).</summary>
    public string ChatToneNotes { get; private set; } = string.Empty;

    /// <summary>Explicit vocabulary, kept in S3 (PRD §13.3).</summary>
    public SensitiveTextRef? SensitiveVocabulary { get; private set; }

    public Explicitness MinExplicitness { get; private set; } = Explicitness.SfwOnly;

    public Explicitness MaxExplicitness { get; private set; } = Explicitness.SfwOnly;

    public List<Platform> AllowedPlatforms { get; private set; } = [];

    public NicheReviewState ReviewState { get; private set; } = NicheReviewState.Draft;

    /// <summary>Why the gate rejected it, or null.</summary>
    public string? ReviewNotes { get; private set; }

    public DateTimeOffset? ReviewedAt { get; private set; }

    public static Niche Create(
        string name,
        string description,
        NicheFocus focus,
        IEnumerable<string> visualVocabulary,
        IEnumerable<string> negativeVocabulary,
        string chatToneNotes,
        Explicitness minExplicitness,
        Explicitness maxExplicitness,
        IEnumerable<Platform> allowedPlatforms,
        SensitiveTextRef? sensitiveVocabulary = null)
    {
        var niche = new Niche();
        niche.Update(name, description, focus, visualVocabulary, negativeVocabulary, chatToneNotes, minExplicitness, maxExplicitness, allowedPlatforms, sensitiveVocabulary);
        return niche;
    }

    /// <summary>Any edit sends the niche back to Draft: it must pass the gate again.</summary>
    public void Update(
        string name,
        string description,
        NicheFocus focus,
        IEnumerable<string> visualVocabulary,
        IEnumerable<string> negativeVocabulary,
        string chatToneNotes,
        Explicitness minExplicitness,
        Explicitness maxExplicitness,
        IEnumerable<Platform> allowedPlatforms,
        SensitiveTextRef? sensitiveVocabulary)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainRuleException("A niche needs a name.");
        }

        if (minExplicitness > maxExplicitness)
        {
            throw new DomainRuleException("Minimum explicitness can't be above the maximum.");
        }

        var platforms = allowedPlatforms.Distinct().ToList();
        if (platforms.Count == 0)
        {
            throw new DomainRuleException("A niche must allow at least one platform.");
        }

        if (platforms.Contains(Platform.Instagram) && minExplicitness != Explicitness.SfwOnly)
        {
            throw new DomainRuleException("Instagram is SFW only: a niche allowed there must work at SFW level.");
        }

        if (sensitiveVocabulary is not null && maxExplicitness == Explicitness.SfwOnly)
        {
            throw new DomainRuleException("An SFW-only niche has no explicit vocabulary.");
        }

        Name = name.Trim();
        Description = description.Trim();
        Focus = focus;
        VisualVocabulary = Clean(visualVocabulary);
        NegativeVocabulary = Clean(negativeVocabulary);
        ChatToneNotes = chatToneNotes.Trim();
        MinExplicitness = minExplicitness;
        MaxExplicitness = maxExplicitness;
        AllowedPlatforms = platforms;
        SensitiveVocabulary = sensitiveVocabulary;
        ReviewState = NicheReviewState.Draft;
        ReviewNotes = null;
        ReviewedAt = null;
    }

    public bool IsUsable => ReviewState == NicheReviewState.Approved;

    public bool AllowsPlatform(Platform platform) => IsUsable && AllowedPlatforms.Contains(platform);

    /// <summary>Only the Safety niche gate calls this.</summary>
    internal void MarkApproved(DateTimeOffset at)
    {
        ReviewState = NicheReviewState.Approved;
        ReviewNotes = null;
        ReviewedAt = at;
    }

    internal void MarkRejected(string reasons, DateTimeOffset at)
    {
        ReviewState = NicheReviewState.Rejected;
        ReviewNotes = reasons;
        ReviewedAt = at;
    }

    internal static List<string> Clean(IEnumerable<string> values) =>
        [.. values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>A niche on a character, weighted 1 (occasional) to 10 (main focus).</summary>
public sealed class CharacterNiche : Entity
{
    private CharacterNiche()
    {
    }

    internal CharacterNiche(Guid characterId, Guid nicheId, int weight)
    {
        CharacterId = characterId;
        NicheId = nicheId;
        SetWeight(weight);
    }

    public Guid CharacterId { get; private set; }

    public Guid NicheId { get; private set; }

    public int Weight { get; private set; }

    public void SetWeight(int weight)
    {
        if (weight is < 1 or > 10)
        {
            throw new DomainRuleException("Niche weight ranges from 1 to 10.");
        }

        Weight = weight;
    }
}

/// <summary>
/// One axis that makes a character distinct: age band, body type, enhancements, focus, aesthetic…
/// (PRD §6.11). Data, extensible by the operator.
/// </summary>
public sealed class ArchetypeDimension : Entity
{
    private ArchetypeDimension()
    {
    }

    public string Name { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public List<string> Values { get; private set; } = [];

    public static ArchetypeDimension Create(string name, string description, IEnumerable<string> values)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainRuleException("A dimension needs a name.");
        }

        var list = Niche.Clean(values);
        if (list.Count == 0)
        {
            throw new DomainRuleException("A dimension needs at least one value.");
        }

        return new ArchetypeDimension { Name = name.Trim(), Description = description.Trim(), Values = list };
    }

    public void AddValue(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !Values.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            Values.Add(value.Trim());
        }
    }

    public bool Allows(string value) => Values.Contains(value, StringComparer.OrdinalIgnoreCase);
}
