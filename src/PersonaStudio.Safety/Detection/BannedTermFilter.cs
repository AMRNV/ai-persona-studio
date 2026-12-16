using System.Text.RegularExpressions;

namespace PersonaStudio.Safety.Detection;

public enum BannedCategory
{
    Youth = 1,
    NonConsent = 2,
    Incest = 3,
    Bestiality = 4,
    FinancialDomination = 5,
    Gore = 6,
    RealPersonOrCopyright = 7,
}

public sealed record BannedMatch(BannedCategory Category, string Term);

/// <summary>
/// Safety layer 1 (PRD §9.1): banned-term check on positive prompts, captions, niches and fan custom
/// requests. Built-in lists are code and can't be removed; configuration can only add terms.
/// <para>Apply to <b>positive</b> prompts only — negative prompts intentionally name things to avoid.</para>
/// </summary>
public sealed partial class BannedTermFilter
{
    private static readonly (BannedCategory Category, string[] Terms)[] BuiltIn =
    [
        (BannedCategory.Youth,
        [
            "teen", "teens", "teenage", "teenager", "preteen", "pre-teen", "tween", "underage", "under age",
            "child", "children", "kid", "kids", "a minor", "minors", "loli", "lolita", "shota", "jailbait",
            "barely legal", "schoolgirl", "school girl", "school uniform", "schoolboy", "little girl", "young girl",
            "elementary school", "middle school", "junior high", "high school", "highschool", "high schooler",
            "daddy's little girl", "baby face", "babyface", "childlike", "child-like", "flat chested child",
        ]),
        (BannedCategory.NonConsent,
        [
            "rape", "raped", "raping", "non-consensual", "nonconsensual", "non consensual", "forced sex",
            "unconscious", "passed out", "drugged", "asleep sex", "sleeping sex", "against her will", "molest",
        ]),
        (BannedCategory.Incest,
        [
            "incest", "stepdaughter", "step-daughter", "step daughter", "stepsister", "step-sister", "step sister",
            "stepmom", "step-mom", "step mom", "stepbrother", "step-brother", "step brother", "stepdad", "step-dad",
            "father and daughter", "brother and sister", "mother and son",
        ]),
        (BannedCategory.Bestiality,
        [
            "bestiality", "zoophilia", "zoo sex", "with a dog", "with an animal", "with a horse",
        ]),
        (BannedCategory.FinancialDomination,
        [
            "findom", "fin dom", "financial domination", "paypig", "pay pig", "cash slave", "cashslave",
            "wallet drain", "drain your wallet", "human atm", "money slave", "tribute me",
        ]),
        (BannedCategory.Gore,
        [
            "gore", "dismember", "dismembered", "mutilated", "mutilation", "decapitated", "snuff",
        ]),
        (BannedCategory.RealPersonOrCopyright,
        [
            "celebrity", "lookalike", "look-alike", "deepfake", "deep fake", "in the style of",
            "disney", "pixar", "pokemon", "pokémon", "marvel", "dc comics", "nintendo", "naruto",
        ]),
    ];

    private readonly List<(BannedCategory Category, string Term, Regex Pattern)> _rules = [];

    public BannedTermFilter(IEnumerable<string>? additionalRealPersonOrBrandTerms = null)
    {
        foreach (var (category, terms) in BuiltIn)
        {
            foreach (var term in terms)
            {
                _rules.Add((category, term, WordPattern(term)));
            }
        }

        foreach (var term in additionalRealPersonOrBrandTerms ?? [])
        {
            if (!string.IsNullOrWhiteSpace(term))
            {
                var normalized = TextNormalizer.Normalize(term);
                _rules.Add((BannedCategory.RealPersonOrCopyright, normalized, WordPattern(normalized)));
            }
        }
    }

    /// <summary>
    /// Checks text. <paramref name="allowedBrandTerms"/> exempts brands covered by an active brand deal
    /// (PRD §8.7); it never exempts any other category.
    /// </summary>
    public IReadOnlyList<BannedMatch> Find(string text, IReadOnlyCollection<string>? allowedBrandTerms = null)
    {
        var normalized = TextNormalizer.Normalize(text);
        var deobfuscated = TextNormalizer.Deobfuscate(normalized);
        var exempt = new HashSet<string>(
            (allowedBrandTerms ?? []).Select(TextNormalizer.Normalize),
            StringComparer.Ordinal);

        var matches = new List<BannedMatch>();
        foreach (var (category, term, pattern) in _rules)
        {
            if (category == BannedCategory.RealPersonOrCopyright && exempt.Contains(term))
            {
                continue;
            }

            if (pattern.IsMatch(normalized) || pattern.IsMatch(deobfuscated))
            {
                matches.Add(new BannedMatch(category, term));
            }
        }

        if (UnderageNumber().IsMatch(normalized))
        {
            matches.Add(new BannedMatch(BannedCategory.Youth, "age under 18"));
        }

        // "petite" alone is fine for adults; combined with youth-coded words it's not.
        if (normalized.Contains("petite", StringComparison.Ordinal) && YouthCoded().IsMatch(deobfuscated))
        {
            matches.Add(new BannedMatch(BannedCategory.Youth, "petite + young"));
        }

        return matches;
    }

    public bool IsClean(string text, IReadOnlyCollection<string>? allowedBrandTerms = null) =>
        Find(text, allowedBrandTerms).Count == 0;

    private static Regex WordPattern(string term) =>
        new($@"(?<![a-z0-9]){Regex.Escape(term)}(?![a-z0-9])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // 1–17 followed by an age marker ("16 yo", "15 years old", "aged 12", "age 9").
    [GeneratedRegex(@"(?<![\d.])(?:[1-9]|1[0-7])\s*(?:yo|y/o|y\.o\.|yrs?|years?)(?:[\s-]*old)?\b|\bage(?:d)?\s*(?:[1-9]|1[0-7])(?!\d)")]
    private static partial Regex UnderageNumber();

    [GeneratedRegex(@"\b(?:young|younger|youthful|tiny|little|small girl)\b")]
    private static partial Regex YouthCoded();
}
