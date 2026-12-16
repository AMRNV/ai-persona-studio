namespace PersonaStudio.Safety.Policy;

/// <summary>
/// Proof that a value passed the <see cref="WellbeingPolicyEngine"/> (ADR-0008).
/// <para>
/// Sealed, with an internal constructor: code outside this assembly cannot create one. Platform
/// adapters only accept <c>PolicyCleared&lt;T&gt;</c>, so nothing reaches a fan without the policy.
/// </para>
/// </summary>
public sealed class PolicyCleared<T>
    where T : notnull
{
    internal PolicyCleared(T value, Guid decisionId, DateTimeOffset clearedAt, IReadOnlyList<string> checksPassed)
    {
        Value = value;
        DecisionId = decisionId;
        ClearedAt = clearedAt;
        ChecksPassed = checksPassed;
    }

    public T Value { get; }

    public Guid DecisionId { get; }

    public DateTimeOffset ClearedAt { get; }

    public IReadOnlyList<string> ChecksPassed { get; }
}

/// <summary>Outcome of a policy evaluation: either cleared, or refused with reasons.</summary>
public sealed class PolicyDecision<T>
    where T : notnull
{
    private PolicyDecision(PolicyCleared<T>? cleared, IReadOnlyList<PolicyViolation> violations)
    {
        Cleared = cleared;
        Violations = violations;
    }

    public PolicyCleared<T>? Cleared { get; }

    public IReadOnlyList<PolicyViolation> Violations { get; }

    public bool IsCleared => Cleared is not null;

    internal static PolicyDecision<T> Allow(PolicyCleared<T> cleared) => new(cleared, []);

    internal static PolicyDecision<T> Refuse(IReadOnlyList<PolicyViolation> violations) => new(null, violations);
}

public sealed record PolicyViolation(string Code, string Explanation);

/// <summary>Stable violation codes, used in the audit log and tests.</summary>
public static class ViolationCodes
{
    public const string KillSwitch = "kill-switch";
    public const string CharacterNotActive = "character-not-active";
    public const string MinorBlocked = "minor-blocked";
    public const string Graduated = "graduated-no-contact";
    public const string SellingBlocked = "selling-blocked";
    public const string MonthlyCap = "monthly-cap";
    public const string NewFanCap = "new-fan-cap";
    public const string VelocityCap = "velocity-cap";
    public const string SelfLimit = "self-limit";
    public const string OfferFrequency = "offer-frequency";
    public const string WinBackInterval = "win-back-interval";
    public const string DistressInConversation = "distress-in-conversation";
    public const string PressureAfterNo = "pressure-after-no";
    public const string DarkPattern = "dark-pattern";
    public const string BannedTerm = "banned-term";
    public const string InstagramWindow = "instagram-24h-window";
    public const string InstagramNotSfw = "instagram-not-sfw";
    public const string MissingAiLabel = "missing-ai-label";
    public const string MissingAdDisclosure = "missing-ad-disclosure";
    public const string NotApproved = "not-operator-approved";
    public const string RateLimit = "rate-limit";
    public const string OutsideDaytime = "outside-fan-daytime";
    public const string OfferInMessage = "offer-must-use-offer-path";
}
