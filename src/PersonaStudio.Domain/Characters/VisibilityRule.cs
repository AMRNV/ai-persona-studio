using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Characters;

public enum RuleStrictness
{
    /// <summary>Never broken (e.g. "face never shown").</summary>
    Hard = 1,

    /// <summary>Allowed sometimes, at a target frequency, with random timing (PRD §6.7).</summary>
    Soft = 2,
}

public sealed class VisibilityRule : Entity
{
    private VisibilityRule()
    {
    }

    internal VisibilityRule(Guid characterId, string subject, RuleStrictness strictness, double targetFrequency)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new DomainRuleException("A visibility rule needs a subject, e.g. \"face\".");
        }

        if (strictness == RuleStrictness.Hard && targetFrequency != 0)
        {
            throw new DomainRuleException("A hard rule never allows the subject; its frequency must be 0.");
        }

        if (targetFrequency is < 0 or > 1)
        {
            throw new DomainRuleException("Target frequency is a fraction between 0 and 1.");
        }

        CharacterId = characterId;
        Subject = subject;
        Strictness = strictness;
        TargetFrequency = targetFrequency;
    }

    public Guid CharacterId { get; private set; }

    /// <summary>What is restricted, e.g. "face", "legs above knee", "nudity".</summary>
    public string Subject { get; private set; } = string.Empty;

    public RuleStrictness Strictness { get; private set; }

    /// <summary>For soft rules: the long-run fraction of posts that may show the subject.</summary>
    public double TargetFrequency { get; private set; }

    /// <summary>Allowed framings when the subject is shown, e.g. "partly hidden by hair".</summary>
    public List<string> AllowedFramings { get; private set; } = [];

    /// <summary>Prompt directive when the subject is hidden, e.g. "face out of frame, cropped at the lips".</summary>
    public string HiddenDirective { get; private set; } = string.Empty;

    /// <summary>Negative-prompt terms when the subject is hidden, e.g. "face, eyes".</summary>
    public List<string> HiddenNegativeTerms { get; private set; } = [];

    /// <summary>True for rules about the face: image QC checks face detection against them (PRD §6.7).</summary>
    public bool IsFaceRule => Subject.Contains("face", StringComparison.OrdinalIgnoreCase);

    public void ConfigurePrompting(string hiddenDirective, IEnumerable<string> hiddenNegativeTerms, IEnumerable<string> allowedFramings)
    {
        HiddenDirective = hiddenDirective.Trim();
        HiddenNegativeTerms = Niches.Niche.Clean(hiddenNegativeTerms);
        AllowedFramings = Niches.Niche.Clean(allowedFramings);
    }
}

/// <summary>
/// Decides, per post, whether a soft rule is relaxed. Random timing (never a fixed rhythm) while the
/// long-run frequency converges on the target (PRD §6.7).
/// </summary>
public static class SoftRuleScheduler
{
    /// <param name="rule">The rule being evaluated.</param>
    /// <param name="postsSoFar">Posts already published that this rule applied to.</param>
    /// <param name="timesShownSoFar">How many of those showed the subject.</param>
    /// <param name="random">Randomness source (seeded in tests).</param>
    public static bool ShouldRelax(VisibilityRule rule, int postsSoFar, int timesShownSoFar, Random random)
    {
        if (rule.Strictness == RuleStrictness.Hard || rule.TargetFrequency <= 0)
        {
            return false;
        }

        var target = rule.TargetFrequency;

        // Expected count after this post vs. actual: nudge the probability toward the target
        // without making it deterministic.
        var deficit = (target * (postsSoFar + 1)) - timesShownSoFar;
        var probability = Math.Clamp(target + (deficit * target), 0, Math.Min(1, target * 3));
        return random.NextDouble() < probability;
    }
}
