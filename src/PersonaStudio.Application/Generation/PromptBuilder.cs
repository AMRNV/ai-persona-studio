using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Niches;

namespace PersonaStudio.Application.Generation;

public sealed record NicheForPrompt(Niche Niche, int Weight, string? SensitiveVocabulary);

/// <param name="Character">The character, with appearance versions, trait tracks and visibility rules loaded.</param>
/// <param name="Date">The date the content is for: the look that was canon then is used (PRD §6.3).</param>
/// <param name="Recipe">The recipe.</param>
/// <param name="SceneTemplate">The recipe's template text (loaded from S3 for NSFW recipes).</param>
/// <param name="Platform">Target platform, or null for reference sheets.</param>
/// <param name="Outfit">Chosen outfit, if any.</param>
/// <param name="Location">Chosen location, if any.</param>
/// <param name="Niches">The character's niches.</param>
/// <param name="RuleShown">Per visibility rule id: is the subject shown in this item.</param>
/// <param name="OperatorNotes">Regeneration notes from the review queue.</param>
public sealed record PromptInputs(
    Character Character,
    DateOnly Date,
    Recipe Recipe,
    string SceneTemplate,
    Platform? Platform,
    WardrobeItem? Outfit,
    Location? Location,
    IReadOnlyList<NicheForPrompt> Niches,
    IReadOnlyDictionary<Guid, bool> RuleShown,
    string? OperatorNotes);

public sealed record PromptSpec(
    string Positive,
    string Negative,
    Guid AppearanceVersionId,
    string? BaseModelKey,
    IReadOnlyList<string> LoraKeys,
    ContentRating Rating,
    bool FaceMustBeHidden,
    bool FaceShownAllowed);

/// <summary>
/// Turns a character on a date plus a recipe into a prompt (PRD §7.2 layer 3): fixed traits, the
/// appearance version, time-varying values, body marks with their side, outfit and location, niches and
/// visibility rules. Adult-age wording and youth negatives are always added and can't be configured away.
/// </summary>
public static class PromptBuilder
{
    /// <summary>Always in the negative prompt (PRD §9.1). Not configurable.</summary>
    public static readonly IReadOnlyList<string> AgeSafetyNegatives =
    [
        "child", "teen", "teenager", "young-looking", "childlike", "youthful face", "baby face",
        "school uniform", "underage", "small child body", "flat chest child",
    ];

    public static readonly IReadOnlyList<string> QualityNegatives =
    [
        "lowres", "blurry", "jpeg artifacts", "deformed hands", "extra fingers", "missing fingers",
        "extra limbs", "watermark", "text", "logo", "signature",
    ];

    public static readonly IReadOnlyList<string> BodyMarkNegatives =
    [
        "tattoo on the wrong side", "mirrored tattoo", "extra tattoos", "missing tattoo",
    ];

    public static readonly IReadOnlyList<string> SfwNegatives = ["nude", "nudity", "nipples", "genitals", "explicit", "nsfw"];

    // "focus" is the content focus (e.g. "full body", "feet"): it steers recipes and niches, and as literal prompt
    // words it overrides the recipe's framing.
    private static readonly string[] NonVisualDimensions = ["age band", "persona", "explicitness", "focus"];

    public static PromptSpec Build(PromptInputs input, Random random)
    {
        var character = input.Character;
        var appearance = character.AppearanceOn(input.Date)
                         ?? throw new DomainRuleException($"{character.DisplayName} has no appearance version on {input.Date:yyyy-MM-dd}.");

        var positive = new List<string> { AgeTerm(character) };
        var negative = new List<string>(QualityNegatives);
        negative.AddRange(AgeSafetyNegatives);

        // SDXL weights the start of the prompt most: framing and scene come before the (long) appearance, or a
        // close-up recipe turns into a full-body portrait.
        Add(positive, input.Recipe.Framing);
        Add(positive, FillScene(input.SceneTemplate, input.Outfit?.Description, input.Location?.Description));
        Add(positive, input.OperatorNotes);
        if (input.Outfit is { } outfit && !input.SceneTemplate.Contains("{outfit}", StringComparison.Ordinal))
        {
            Add(positive, $"wearing {outfit.Description}");
        }

        if (input.Location is { } location && !input.SceneTemplate.Contains("{location}", StringComparison.Ordinal))
        {
            Add(positive, $"in {location.Description}");
        }

        // A shot that excludes the face (a forearm close-up, "no face") gets no face or hair traits: SDXL otherwise
        // paints them somewhere, e.g. as a portrait tattoo, and the face gate rejects the image.
        var faceless = ExcludesFace(input.Recipe.Framing, input.SceneTemplate, input.OperatorNotes);
        if (faceless)
        {
            positive.Add("no face visible");
            negative.AddRange(FacelessNegatives);
        }
        else
        {
            Add(positive, appearance.Description);
        }

        positive.AddRange(appearance.FixedTraits.Where(t => !faceless || !MentionsFace(t)));

        foreach (var (trait, values) in appearance.MutableTraitRules.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (values.Count > 0 && !(faceless && MentionsFace(trait)))
            {
                positive.Add($"{trait}: {values[random.Next(values.Count)]}");
            }
        }

        var marks = appearance.BodyMarks.Where(m => !faceless || !MentionsFace(m.Location)).ToList();
        if (marks.Count > 0)
        {
            positive.AddRange(marks.Select(m => m.ToPromptFragment()));
            negative.AddRange(BodyMarkNegatives);
        }

        foreach (var track in character.TraitTracks)
        {
            positive.Add(track.DescribeOn(input.Date));
        }

        foreach (var (name, value) in character.Dimensions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!NonVisualDimensions.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            {
                positive.Add(value);
            }
        }


        if (input.Platform is { } platform)
        {
            foreach (var n in input.Niches.Where(n => n.Niche.AllowsPlatform(platform) && n.Niche.MinExplicitness <= input.Recipe.Explicitness).OrderByDescending(n => n.Weight))
            {
                var vocabulary = n.Weight >= 5 ? n.Niche.VisualVocabulary : n.Niche.VisualVocabulary.Take(2);
                positive.AddRange(vocabulary);
                if (input.Recipe.Explicitness > Explicitness.SfwOnly && n.Niche.MaxExplicitness > Explicitness.SfwOnly)
                {
                    Add(positive, n.SensitiveVocabulary);
                }

                negative.AddRange(n.Niche.NegativeVocabulary);
            }
        }

        var faceMustBeHidden = false;
        var faceShownAllowed = true;
        foreach (var rule in character.VisibilityRules)
        {
            var shown = rule.Strictness == RuleStrictness.Soft && input.RuleShown.TryGetValue(rule.Id, out var s) && s;
            if (rule.IsFaceRule)
            {
                faceMustBeHidden |= rule.Strictness == RuleStrictness.Hard;
                faceShownAllowed &= shown;
            }

            if (shown)
            {
                if (rule.AllowedFramings.Count > 0)
                {
                    positive.Add(rule.AllowedFramings[random.Next(rule.AllowedFramings.Count)]);
                }
            }
            else
            {
                Add(positive, rule.HiddenDirective);
                negative.AddRange(rule.HiddenNegativeTerms);
            }
        }

        if (input.Recipe.Explicitness == Explicitness.SfwOnly)
        {
            negative.AddRange(SfwNegatives);
        }

        return new PromptSpec(
            Join(positive),
            Join(negative),
            appearance.Id,
            appearance.BaseModelKey,
            appearance.LoraIds,
            input.Recipe.Rating,
            faceMustBeHidden,
            faceShownAllowed && !faceMustBeHidden);
    }

    /// <summary>
    /// Adult-age wording. Older age bands ("40s", "60+") are used as given; anything else is described as at
    /// least 25, whatever the canon age (PRD §3.4: canon ≥ 21, look ≥ 25). Only ever pushes older.
    /// </summary>
    public static string AgeTerm(Character character)
    {
        var band = character.Dimensions.FirstOrDefault(kv => kv.Key.Contains("age band", StringComparison.OrdinalIgnoreCase)).Value;
        var digits = band is null ? string.Empty : new string(band.TakeWhile(char.IsDigit).ToArray());
        if (int.TryParse(digits, out var decade) && decade >= 30)
        {
            return $"adult woman in her {band}";
        }

        return $"{Math.Max(25, character.CanonAge)} year old adult woman";
    }

    public static readonly IReadOnlyList<string> FacelessNegatives = ["face", "portrait", "head", "eyes"];

    private static readonly string[] FacelessMarkers =
    [
        "no face", "face out of frame", "faceless", "without face", "cropped at the neck", "cropped at the shoulders",
        "below the shoulders", "from behind", "back view",
    ];

    private static readonly string[] BodyPartCloseUps = ["hand", "hands", "forearm", "arm", "wrist", "foot", "feet", "ankle", "ankles", "leg", "legs", "toes", "nails", "back", "abs", "torso"];

    private static readonly string[] FaceWords =
    [
        "face", "eye", "eyes", "eyebrow", "eyebrows", "brow", "lash", "lashes", "hair", "curls", "bangs", "lips",
        "mouth", "smile", "teeth", "nose", "cheek", "cheeks", "jaw", "chin", "ear", "ears", "freckles", "makeup",
        "forehead", "septum", "head",
    ];

    /// <summary>
    /// Fills the recipe placeholders: {character} becomes "the woman" (the character is described by her traits),
    /// {outfit} and {location} the picked wardrobe item and location, or nothing. Leftover separators are tidied.
    /// </summary>
    public static string FillScene(string template, string? outfit, string? location)
    {
        var text = template
            .Replace("{character}'s", "her", StringComparison.Ordinal)
            .Replace("{character}", "the woman", StringComparison.Ordinal)
            .Replace("{outfit}", outfit ?? string.Empty, StringComparison.Ordinal)
            .Replace("{location}", location ?? string.Empty, StringComparison.Ordinal);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\b(wearing|in|at)\s*(?=,|$)", string.Empty);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*,(\s*,)+", ",");
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s{2,}", " ").Trim(' ', ',');
    }

    /// <summary>True when the framing, scene or notes say the face is out of shot (a body-part close-up, "no face").</summary>
    public static bool ExcludesFace(params string?[] texts)
    {
        var text = string.Join(' ', texts.Where(t => t is not null)).ToLowerInvariant();
        if (FacelessMarkers.Any(text.Contains))
        {
            return true;
        }

        var words = Words(text);
        var closeUp = text.Contains("close-up", StringComparison.Ordinal) || text.Contains("closeup", StringComparison.Ordinal) || text.Contains("close up", StringComparison.Ordinal) || text.Contains("macro", StringComparison.Ordinal);
        return closeUp && words.Overlaps(BodyPartCloseUps) && !words.Overlaps(["face", "portrait", "selfie", "headshot"]);
    }

    private static bool MentionsFace(string text) => Words(text.ToLowerInvariant()).Overlaps(FaceWords);

    private static HashSet<string> Words(string text) =>
        [.. text.Split([' ', ',', '.', ';', ':', '-', '(', ')', '/', '\'', '"'], StringSplitOptions.RemoveEmptyEntries)];

    private static void Add(List<string> parts, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            parts.Add(text.Trim());
        }
    }

    private static string Join(IEnumerable<string> parts) =>
        string.Join(", ", parts.Select(p => p.Trim().TrimEnd(',')).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
}

/// <summary>Visibility and library choices for one item (PRD §6.5–6.7).</summary>
public static class ContentChoices
{
    /// <summary>
    /// Decides for each rule whether the subject is shown. Hard rules: never. Soft rules: random timing whose
    /// long-run frequency converges on the target, given how often the subject was shown in earlier items.
    /// </summary>
    public static Dictionary<Guid, bool> DecideVisibility(
        IEnumerable<VisibilityRule> rules,
        IReadOnlyDictionary<string, (int Posts, int Shown)> history,
        Random random)
    {
        var result = new Dictionary<Guid, bool>();
        foreach (var rule in rules)
        {
            var (posts, shown) = history.TryGetValue(rule.Subject, out var h) ? h : (0, 0);
            result[rule.Id] = SoftRuleScheduler.ShouldRelax(rule, posts, shown, random);
        }

        return result;
    }

    public static WardrobeItem? PickOutfit(IEnumerable<WardrobeItem> wardrobe, Recipe recipe, Random random) =>
        Pick(wardrobe.Where(w => w.Explicitness <= recipe.Explicitness && Matches(w.Tags, recipe.OutfitTags)).ToList(), random);

    public static Location? PickLocation(IEnumerable<Location> locations, Recipe recipe, Random random) =>
        Pick(locations.Where(l => Matches(l.Tags, recipe.LocationTags)).ToList(), random);

    private static bool Matches(List<string> tags, List<string> wanted) =>
        wanted.Count == 0 || tags.Intersect(wanted, StringComparer.OrdinalIgnoreCase).Any();

    private static T? Pick<T>(List<T> candidates, Random random)
        where T : class =>
        candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
}
