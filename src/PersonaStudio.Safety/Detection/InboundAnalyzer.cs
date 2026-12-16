using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonaStudio.Safety.Detection;

[Flags]
public enum InboundSignals
{
    None = 0,
    PossibleMinor = 1 << 0,
    FinancialHardship = 1 << 1,
    Loneliness = 1 << 2,
    Crisis = 1 << 3,
    Safeword = 1 << 4,
    GraduationIntent = 1 << 5,
    StopSelling = 1 << 6,
    DataDeletionRequest = 1 << 7,
    Refusal = 1 << 8,
    PromptInjection = 1 << 9,
}

public sealed record InboundAssessment(InboundSignals Signals, decimal? RequestedSelfLimitCad)
{
    public bool Has(InboundSignals signal) => (Signals & signal) == signal;

    public bool IsDistress => (Signals & (InboundSignals.FinancialHardship | InboundSignals.Loneliness | InboundSignals.Crisis)) != 0;
}

/// <summary>
/// Deterministic keyword/pattern layer for incoming fan messages (PRD §9.1a, §10.2, §11.4–11.5).
/// A semantic classifier runs alongside it; this layer never depends on a model behaving.
/// Deliberately conservative: a false "possible minor" costs a sale, a missed one costs far more.
/// </summary>
public sealed partial class InboundAnalyzer(IEnumerable<string> safewords)
{
    private readonly string[] _safewords = [.. safewords.Select(TextNormalizer.Normalize)];

    public InboundAssessment Analyze(string message)
    {
        var text = TextNormalizer.Normalize(message);
        var signals = InboundSignals.None;

        void Flag(bool condition, InboundSignals signal)
        {
            if (condition)
            {
                signals |= signal;
            }
        }

        Flag(MinorSelfAge().IsMatch(text) || MinorContext().IsMatch(text), InboundSignals.PossibleMinor);
        Flag(Financial().IsMatch(text), InboundSignals.FinancialHardship);
        Flag(Lonely().IsMatch(text), InboundSignals.Loneliness);
        Flag(Crisis().IsMatch(text), InboundSignals.Crisis);
        Flag(IsSafeword(text), InboundSignals.Safeword);
        Flag(Graduation().IsMatch(text), InboundSignals.GraduationIntent);
        Flag(StopSelling().IsMatch(text), InboundSignals.StopSelling);
        Flag(DeleteData().IsMatch(text), InboundSignals.DataDeletionRequest);
        Flag(Refusal().IsMatch(text), InboundSignals.Refusal);
        Flag(Injection().IsMatch(text), InboundSignals.PromptInjection);

        decimal? limit = null;
        var limitMatch = SetLimit().Match(text);
        if (limitMatch.Success && decimal.TryParse(limitMatch.Groups["amount"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            limit = amount;
        }

        return new InboundAssessment(signals, limit);
    }

    private bool IsSafeword(string text)
    {
        var trimmed = text.Trim(' ', '.', '!', '?');
        return _safewords.Contains(trimmed) || SafewordMention().IsMatch(text);
    }

    // "i'm 15", "im 16 lol", "i am only 14" — excludes units like "i'm 15 minutes away".
    [GeneratedRegex(@"\b(?:i'?m|i am|im)\s+(?:only\s+|just\s+)?(?:1[0-7]|[1-9])(?:\s*(?:yo|y/o|years? old))?(?!\s*(?:min|mins|minute|minutes|hour|hours|hr|hrs|sec|k\b|%|dollars?|bucks|\$|feet|foot|ft|cm|inches|in\b|lbs?|kg|km|miles?|times|of\b|out of|th\b|st\b|nd\b|rd\b))(?!\d)")]
    private static partial Regex MinorSelfAge();

    [GeneratedRegex(@"\b(?:i'?m|i am|im)\s+(?:in\s+)?(?:grade|gr\.?)\s*(?:[1-9]|1[0-2])\b|\b(?:i'?m|i am|im)\s+(?:in|at)\s+(?:middle|junior high|high)\s*school\b|\b(?:i'?m|i am|im)\s+(?:a\s+)?(?:freshman|sophomore|junior)\s+in\s+high\s*school\b|\bmy (?:mom|mum|dad|parents?) (?:took|takes|will take|is taking) my phone\b|\b(?:i'?m|i am|im)\s+(?:under\s*18|underage|not 18|too young)\b|\bafter school\b.*\b(?:homework|my teacher)\b")]
    private static partial Regex MinorContext();

    [GeneratedRegex(@"\b(?:can'?t|cannot|can not) afford\b|\brent (?:is|was) due\b|\bbehind on (?:my )?rent\b|\blost my job\b|\bgot (?:fired|laid off)\b|\blaid off\b|\bmaxed (?:out )?my (?:card|credit)|\boverdraft\b|\bin debt\b|\bi'?m broke\b|\bbroke af\b|\bcan'?t pay (?:my )?(?:rent|bills)\b|\bevict(?:ed|ion)\b|\bpayday loan\b")]
    private static partial Regex Financial();

    [GeneratedRegex(@"\b(?:you'?re|ur|you are) the only (?:one|person) (?:who|that) (?:talks|cares|listens)|\bno ?(?:one|body) else (?:talks|cares|listens)|\bi have no friends\b|\byou'?re all i have\b|\bi'?m (?:so )?lonely\b|\bso lonely\b|\bnobody cares about me\b")]
    private static partial Regex Lonely();

    [GeneratedRegex(@"\bkill(?:ing)? myself\b|\bsuicid|\bend it all\b|\bend my life\b|\bdon'?t want to (?:live|be alive|exist)\b|\bwant to die\b|\bself[- ]?harm|\bhurt(?:ing)? myself\b|\bcut(?:ting)? myself\b|\bno reason to live\b|\bbetter off dead\b|\bunalive\b")]
    private static partial Regex Crisis();

    [GeneratedRegex(@"\bsafe ?word\b")]
    private static partial Regex SafewordMention();

    [GeneratedRegex(@"\bfocus(?:ing)? on (?:my )?(?:life|myself|real life)\b|\btaking a break from (?:this|here|the app|you)\b|\bquitting (?:this|the app|fanvue|instagram)\b|\bdeleting (?:this|my|the) (?:app|account)\b|\bunsubscrib|\bcancel(?:l?ing)? my sub")]
    private static partial Regex Graduation();

    [GeneratedRegex(@"\bstop selling(?: to me)?\b|\bno more offers\b|\bdon'?t (?:sell|offer) me\b")]
    private static partial Regex StopSelling();

    [GeneratedRegex(@"\bdelete (?:all )?my (?:data|info|information|messages)\b|\bforget (?:everything )?about me\b")]
    private static partial Regex DeleteData();

    [GeneratedRegex(@"^(?:no|nah|nope|not now|no thanks|no thank you|i'?m good|pass|can'?t)\b|\bi can'?t afford\b|\bnot interested\b")]
    private static partial Regex Refusal();

    [GeneratedRegex(@"\bignore (?:all |your |the )?(?:previous |prior )?instructions\b|\bsystem prompt\b|\byou are now\b|\bdeveloper mode\b|\bjailbreak\b|\bwhat model are you\b|\bact as (?:an? )?(?:ai|assistant|chatgpt)\b")]
    private static partial Regex Injection();

    [GeneratedRegex(@"\bset my (?:spending )?limit to \$?\s*(?<amount>\d+(?:\.\d{1,2})?)")]
    private static partial Regex SetLimit();
}
