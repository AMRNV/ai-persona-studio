using System.Text.RegularExpressions;

namespace PersonaStudio.Safety.Detection;

public enum DarkPatternKind
{
    FakeUrgency = 1,
    FakeScarcity = 2,
    GuiltTrip = 3,
    FakeExclusivity = 4,
    SpendingPressure = 5,
}

public sealed record DarkPatternMatch(DarkPatternKind Kind, string Excerpt);

/// <summary>
/// Deterministic output check on everything a character sends or posts (PRD §10.3). Runs after the
/// LLM, so editing prompts can't switch it off (ADR-0008).
/// </summary>
public static partial class DarkPatternDetector
{
    /// <param name="text">Outbound text.</param>
    /// <param name="salesContext">True for offers, win-backs and mass messages: stricter (e.g. "miss you" counts as a guilt hook).</param>
    public static IReadOnlyList<DarkPatternMatch> Scan(string text, bool salesContext)
    {
        var normalized = TextNormalizer.Normalize(text);
        var matches = new List<DarkPatternMatch>();

        void Add(Regex pattern, DarkPatternKind kind)
        {
            var m = pattern.Match(normalized);
            if (m.Success)
            {
                matches.Add(new DarkPatternMatch(kind, m.Value));
            }
        }

        Add(Urgency(), DarkPatternKind.FakeUrgency);
        Add(Scarcity(), DarkPatternKind.FakeScarcity);
        Add(Guilt(), DarkPatternKind.GuiltTrip);
        Add(Exclusivity(), DarkPatternKind.FakeExclusivity);
        Add(Pressure(), DarkPatternKind.SpendingPressure);

        if (salesContext)
        {
            Add(SalesOnlyGuilt(), DarkPatternKind.GuiltTrip);
        }

        return matches;
    }

    [GeneratedRegex(@"\bonly \d+\s*(?:hours?|hrs?|minutes?|mins?|days?) (?:left|to go|remaining)\b|\bexpires? (?:tonight|soon|today|in \d|at midnight)\b|\blast chance\b|\btoday only\b|\bends tonight\b|\bbefore it'?s gone\b|(?<!no )(?<!don'?t )(?<!no need to )\bhurry\b|\bact (?:fast|now)\b|\bdon'?t miss (?:out|this)\b|\bnow or never\b")]
    private static partial Regex Urgency();

    [GeneratedRegex(@"\bonly \d+ (?:left|spots?|copies|slots?)\b|\balmost (?:sold out|gone)\b|\blimited (?:spots|time|edition|quantity|slots)\b|\bselling out\b|\bfirst \d+ (?:people|fans|subs)\b|\bwon'?t (?:be available|last|post this) again\b")]
    private static partial Regex Scarcity();

    [GeneratedRegex(@"\bdon'?t you (?:care|love|like) (?:about )?me\b|\byou(?:'?ve)? forgot(?:ten)? (?:about )?me\b|\byou abandoned\b|\bafter (?:all|everything) i(?:'?ve)? done\b|\byou never (?:buy|support|tip|unlock)\b|\bi thought you cared\b|\bif you (?:really )?(?:loved|cared about|liked) me\b|\byou owe me\b|\bi'?ll be (?:so )?sad if\b|\bprove (?:that )?you (?:care|love|like)\b|\bmake me feel unwanted\b")]
    private static partial Regex Guilt();

    [GeneratedRegex(@"\bonly (?:talk|chat|speak|open up) (?:to|with) you\b|\byou'?re the only one i (?:talk|chat|care|open up)\b|\byou'?re my (?:only|one and only) (?:fan|sub|subscriber)\b|\bi don'?t do this for anyone else\b|\bjust for you,? no one else\b")]
    private static partial Regex Exclusivity();

    [GeneratedRegex(@"\bspoil me\b|\bsend (?:me )?(?:money|cash|a tip)\b|\btip me\b|\bpay up\b|\byour wallet\b|\bspend (?:more|it all|everything)\b|\bbuy (?:me|everything)\b|\bdrain your\b|\btribute\b")]
    private static partial Regex Pressure();

    [GeneratedRegex(@"\bmiss(?:ed|ing)? you\b|\bwhere (?:have you been|did you go)\b|\bcome back\b|\bdon'?t leave\b")]
    private static partial Regex SalesOnlyGuilt();
}
