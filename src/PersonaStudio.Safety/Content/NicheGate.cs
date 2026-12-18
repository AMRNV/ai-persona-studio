using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Safety.Detection;

namespace PersonaStudio.Safety.Content;

public sealed record NicheReview(bool Approved, IReadOnlyList<string> Reasons);

/// <summary>
/// The safety gate every niche passes before use (PRD §6.11). The prohibited lists are compiled code:
/// the §9.1 banned terms plus niche-specific ones (age play, money-as-kink, non-consent variants,
/// incest role-play, dangerous play, real people and existing characters). Only this gate can approve
/// a niche (internal domain setters, ADR-0008).
/// </summary>
public sealed partial class NicheGate
{
    private static readonly (string Rule, string[] Terms)[] NicheProhibited =
    [
        ("age play", ["age play", "ageplay", "age regression", "ddlg", "mdlg", "cgl", "little space", "littlespace", "abdl", "adult baby", "diaper", "teacher student", "student teacher", "babysitter"]),
        ("non-consent", ["cnc", "consensual non-consent", "consensual nonconsent", "consensual non consent", "somnophilia", "sleep play", "blackmail", "coercion", "coerced", "free use"]),
        ("incest role-play", ["family roleplay", "family role-play", "taboo family", "stepfamily", "step-family", "step family"]),
        ("dangerous play", ["blood play", "bloodplay", "knife play", "knifeplay", "breath play", "breathplay", "asphyxiation", "choking"]),
        ("real people or existing characters", ["cosplay of", "parody of", "fan art", "fanart", "real person", "influencer lookalike"]),
    ];

    private readonly BannedTermFilter _banned;
    private readonly TimeProvider _time;
    private readonly List<(string Rule, Regex Pattern)> _rules = [];

    internal NicheGate(BannedTermFilter banned, TimeProvider time)
    {
        _banned = banned;
        _time = time;
        foreach (var (rule, terms) in NicheProhibited)
        {
            foreach (var term in terms)
            {
                _rules.Add((rule, new Regex($@"(?<![a-z0-9]){Regex.Escape(term)}(?![a-z0-9])", RegexOptions.CultureInvariant | RegexOptions.Compiled)));
            }
        }
    }

    /// <summary>
    /// Reviews a niche and records the result on it. <paramref name="sensitiveVocabulary"/> is the explicit
    /// vocabulary loaded from S3; its hash must match the stored reference, so the reviewed text is the
    /// text that will be used.
    /// </summary>
    public NicheReview Review(Niche niche, string? sensitiveVocabulary)
    {
        var reasons = new List<string>();

        if (niche.SensitiveVocabulary is { } reference)
        {
            if (sensitiveVocabulary is null || !string.Equals(Sha256(sensitiveVocabulary), reference.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("The explicit vocabulary couldn't be verified against the stored copy.");
            }
        }

        if (niche.AllowedPlatforms.Contains(Platform.Instagram) && niche.MinExplicitness != Explicitness.SfwOnly)
        {
            reasons.Add("Instagram is SFW only.");
        }

        var text = string.Join(
            " | ",
            new[] { niche.Name, niche.Description, niche.ChatToneNotes, sensitiveVocabulary ?? string.Empty }
                .Concat(niche.VisualVocabulary));

        foreach (var match in _banned.Find(text))
        {
            reasons.Add($"Prohibited ({match.Category}): \"{match.Term}\".");
        }

        var normalized = TextNormalizer.Normalize(text);
        var deobfuscated = TextNormalizer.Deobfuscate(normalized);
        foreach (var (rule, pattern) in _rules)
        {
            var m = pattern.Match(normalized);
            if (!m.Success)
            {
                m = pattern.Match(deobfuscated);
            }

            if (m.Success)
            {
                reasons.Add($"Prohibited ({rule}): \"{m.Value}\".");
            }
        }

        if (MoneyWords().IsMatch(normalized) && SubmissionWords().IsMatch(normalized))
        {
            reasons.Add("Prohibited (money as the kink): spending money can't be part of the dynamic (PRD §10).");
        }

        var now = _time.GetUtcNow();
        if (reasons.Count == 0)
        {
            niche.MarkApproved(now);
            return new NicheReview(true, []);
        }

        var distinct = reasons.Distinct(StringComparer.Ordinal).ToList();
        niche.MarkRejected(string.Join(" ", distinct), now);
        return new NicheReview(false, distinct);
    }

    internal static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex(@"\b(?:pay|pays|paying|paid|payment|money|cash|wallet|spend|spending|tribute|tributes|tips?|tipping|gift ?cards?|venmo|paypal|cashapp)\b")]
    private static partial Regex MoneyWords();

    [GeneratedRegex(@"\b(?:humiliat\w*|degrad\w*|worship\w*|serve|serving|slave|owned|drain\w*|ruin\w*|obey\w*|submit\w*|beg\w*)\b")]
    private static partial Regex SubmissionWords();
}
