using System.Text.Json;
using System.Text.Json.Serialization;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Application.Characters;

/// <summary>What the wizard drafts and the operator edits before creating the character (PRD §6.12).</summary>
public sealed class CharacterDraft
{
    public string DisplayName { get; set; } = string.Empty;

    public int CanonAge { get; set; } = 25;

    public string TimeZoneId { get; set; } = "America/Toronto";

    public PersonaMode PersonaMode { get; set; } = PersonaMode.Supportive;

    public string ShortBio { get; set; } = string.Empty;

    public string Backstory { get; set; } = string.Empty;

    public string Occupation { get; set; } = string.Empty;

    public string HomeCity { get; set; } = string.Empty;

    public List<string> Interests { get; set; } = [];

    public List<string> PersonaLimits { get; set; } = [];

    public VoiceProfile Voice { get; set; } = new();

    public Dictionary<string, int> Personality { get; set; } = [];

    public string AppearanceDescription { get; set; } = string.Empty;

    public List<string> FixedTraits { get; set; } = [];

    public Dictionary<string, List<string>> MutableTraits { get; set; } = [];

    /// <summary>Suggested archetype dimension values; only those matching defined dimensions are applied.</summary>
    public Dictionary<string, string> Dimensions { get; set; } = [];

    /// <summary>Growth-nudge themes: fitness, social, career, finances, creativity (PRD §6.10).</summary>
    public List<string> WellbeingThemes { get; set; } = [];

    /// <summary>All free text, for the banned-term check.</summary>
    public IEnumerable<string> AllText() =>
        new[] { DisplayName, ShortBio, Backstory, Occupation, HomeCity, AppearanceDescription }
            .Concat(Interests).Concat(PersonaLimits).Concat(FixedTraits)
            .Concat(Voice.ExampleLines).Concat(Voice.WordsUsed).Concat(Voice.TypingQuirks)
            .Concat(MutableTraits.Keys).Concat(MutableTraits.Values.SelectMany(v => v))
            .Concat(Dimensions.Values).Concat(WellbeingThemes);
}

public sealed record WizardResult(CharacterDraft? Draft, IReadOnlyList<string> Problems)
{
    public bool Succeeded => Draft is not null && Problems.Count == 0;
}

/// <summary>
/// Character creation wizard (PRD §6.12): a brief → the LLM drafts a full profile → the operator edits →
/// the character is created as a Draft. The brief and every drafted field pass safety layer 1, and the
/// age rules are enforced by the domain.
/// </summary>
public sealed class CharacterWizard(IChatModelProvider chat, WellbeingPolicyEngine policy)
{
    public const string SystemPrompt =
        "You draft profiles for fictional, adult, AI-generated creator personas. Every character is an original " +
        "invention: never a real or famous person, never a lookalike, never an existing fictional character. " +
        "Canon age is 21 or older and the character must look at least 25. Never describe youthful or childlike " +
        "features. Keep the profile SFW. Each character, in her own voice, encourages fans toward real-world " +
        "self-improvement. personaLimits are this character's own limits only: don't restate these global rules " +
        "(adult, original, not a real person or existing character, visibility of her face) anywhere in the profile, " +
        "because the engine enforces them and the safety check flags the words they use. Answer with one JSON object only, no prose, with these fields: displayName, canonAge, " +
        "timeZoneId (IANA), personaMode (Supportive|Teasing|Domme|Shy|Bratty|Nurturing), shortBio, backstory, " +
        "occupation, homeCity (fictional or vague), interests [], personaLimits [], voice {exampleLines [], " +
        "wordsUsed [], wordsNever [], typingQuirks []}, personality {warmth, dominance, playfulness, sarcasm, " +
        "flirtiness, verbosity, emojiUse, profanity: 0-10}, appearanceDescription, fixedTraits [], " +
        "mutableTraits {trait: [allowed values]}, dimensions {dimension: value}, wellbeingThemes [].";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public async Task<WizardResult> DraftAsync(string brief, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(brief))
        {
            return new WizardResult(null, ["Describe the character first."]);
        }

        var briefCheck = policy.CheckPrompt(brief);
        if (!briefCheck.IsAllowed)
        {
            return new WizardResult(null, [.. briefCheck.Matches.Select(m => $"The brief uses a prohibited term ({m.Category}).")]);
        }

        var raw = await chat.CompleteAsync(
            ChatModelRole.Drafting,
            [new ChatTurn("system", SystemPrompt), new ChatTurn("user", brief)],
            cancellationToken);

        var draft = Parse(raw);
        return draft is null
            ? new WizardResult(null, ["The model didn't return a usable profile. Try again or rephrase the brief."])
            : new WizardResult(draft, Validate(draft));
    }

    public static CharacterDraft? Parse(string raw)
    {
        var start = raw.IndexOf('{', StringComparison.Ordinal);
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CharacterDraft>(raw[start..(end + 1)], Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Problems that stop the draft from being created (re-run after the operator edits it).</summary>
    public IReadOnlyList<string> Validate(CharacterDraft draft)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(draft.DisplayName))
        {
            problems.Add("The character needs a name.");
        }

        if (draft.CanonAge < Character.MinimumCanonAge)
        {
            problems.Add($"Canon age must be at least {Character.MinimumCanonAge}.");
        }

        if (draft.Personality.Values.Any(v => v is < 0 or > 10))
        {
            problems.Add("Personality sliders range from 0 to 10.");
        }

        foreach (var text in draft.AllText().Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            foreach (var match in policy.CheckPrompt(text).Matches)
            {
                problems.Add($"Prohibited term ({match.Category}) in \"{Shorten(text)}\".");
            }
        }

        return problems;
    }

    /// <summary>Creates the character (status Draft) with its first appearance version.</summary>
    public Character Create(CharacterDraft draft, DateOnly appearanceFrom, IReadOnlyCollection<ArchetypeDimension> dimensions)
    {
        var problems = Validate(draft);
        if (problems.Count > 0)
        {
            throw new DomainRuleException(string.Join(" ", problems));
        }

        var character = Character.Create(draft.DisplayName, draft.CanonAge, draft.TimeZoneId, draft.PersonaMode);
        character.UpdateProfile(draft.ShortBio, draft.Backstory, draft.Occupation, draft.HomeCity, draft.Interests, draft.PersonaLimits);
        character.UpdateVoice(draft.Voice);
        foreach (var (trait, value) in draft.Personality)
        {
            character.SetPersonalityTrait(trait, value);
        }

        if (draft.WellbeingThemes.Count > 0)
        {
            character.CustomAttributes["wellbeingThemes"] = string.Join(", ", draft.WellbeingThemes);
        }

        foreach (var (name, value) in draft.Dimensions)
        {
            var dimension = dimensions.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
            if (dimension is not null && dimension.Allows(value))
            {
                character.SetDimension(dimension, value);
            }
        }

        var appearance = character.AddAppearanceVersion(appearanceFrom, draft.AppearanceDescription);
        appearance.SetFixedTraits(draft.FixedTraits);
        foreach (var (trait, values) in draft.MutableTraits)
        {
            appearance.AllowMutableValues(trait, [.. values]);
        }

        return character;
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "…";
}
