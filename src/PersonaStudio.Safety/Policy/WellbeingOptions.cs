namespace PersonaStudio.Safety.Policy;

/// <summary>
/// Operator-tunable wellbeing settings (PRD §10). Values can only be made <b>stricter</b> than the
/// hard-coded <see cref="SafetyLimits"/>; anything looser makes startup fail (ADR-0008).
/// </summary>
public sealed class WellbeingOptions
{
    public const string SectionName = "Wellbeing";

    public decimal MonthlyCapCad { get; set; } = 75m;

    public decimal NewFanCapCad { get; set; } = 30m;

    public decimal VelocityCap24HoursCad { get; set; } = 25m;

    public int NewFanCapDays { get; set; } = 30;

    public int MaxOffersPerDay { get; set; } = 1;

    public int MinMessagesBetweenOffers { get; set; } = 10;

    public int WinBackMinIntervalDays { get; set; } = 30;

    public int ProtectedLockDays { get; set; } = 30;

    public int ReturningLockDays { get; set; } = 30;

    public int SelfLimitRaiseWaitDays { get; set; } = 30;

    public int MaxRepliesPerDay { get; set; } = 60;

    public int MaxRepliesPerTenMinutes { get; set; } = 10;

    /// <summary>Proactive messages only between these local hours in the fan's time zone (PRD §11.6a).</summary>
    public int ProactiveWindowStartHour { get; set; } = 10;

    public int ProactiveWindowEndHour { get; set; } = 21;

    /// <summary>Words that make any persona drop the act immediately (PRD §11.4).</summary>
    public List<string> Safewords { get; set; } = ["red"];

    /// <summary>Extra banned terms (e.g. real-person names). Can only add to the built-in lists.</summary>
    public List<string> AdditionalBannedTerms { get; set; } = [];
}

/// <summary>Hard limits compiled into the Safety assembly. Not configurable.</summary>
public static class SafetyLimits
{
    public const decimal MonthlyCapCeilingCad = 150m;
    public const decimal NewFanCapCeilingCad = 50m;
    public const decimal VelocityCapCeilingCad = 50m;
    public const int NewFanCapDaysFloor = 30;
    public const int MaxOffersPerDayCeiling = 2;
    public const int MinMessagesBetweenOffersFloor = 5;
    public const int WinBackMinIntervalDaysFloor = 30;
    public const int ProtectedLockDaysFloor = 30;
    public const int ReturningLockDaysFloor = 30;
    public const int SelfLimitRaiseWaitDaysFloor = 30;
    public const int MaxRepliesPerDayCeiling = 100;
    public const int MaxRepliesPerTenMinutesCeiling = 15;
    public const int EarliestProactiveHour = 8;
    public const int LatestProactiveHour = 22;
    public const int InstagramWindowHours = 24;

    /// <summary>PRD §9.1 layer 3: any face estimated younger than this is blocked.</summary>
    public const int MinimumEstimatedFaceAge = 25;

    public const int MinimumImageSidePixels = 512;

    /// <summary>Returns every way the options are looser than the limits (empty = valid).</summary>
    public static IReadOnlyList<string> Validate(WellbeingOptions o)
    {
        var problems = new List<string>();

        void Check(bool ok, string message)
        {
            if (!ok)
            {
                problems.Add(message);
            }
        }

        Check(o.MonthlyCapCad is > 0 and <= MonthlyCapCeilingCad, $"MonthlyCapCad must be > 0 and <= {MonthlyCapCeilingCad}.");
        Check(o.NewFanCapCad > 0 && o.NewFanCapCad <= NewFanCapCeilingCad && o.NewFanCapCad <= o.MonthlyCapCad, $"NewFanCapCad must be > 0, <= {NewFanCapCeilingCad} and <= MonthlyCapCad.");
        Check(o.VelocityCap24HoursCad > 0 && o.VelocityCap24HoursCad <= VelocityCapCeilingCad && o.VelocityCap24HoursCad <= o.MonthlyCapCad, $"VelocityCap24HoursCad must be > 0, <= {VelocityCapCeilingCad} and <= MonthlyCapCad.");
        Check(o.NewFanCapDays >= NewFanCapDaysFloor, $"NewFanCapDays must be >= {NewFanCapDaysFloor}.");
        Check(o.MaxOffersPerDay is >= 0 and <= MaxOffersPerDayCeiling, $"MaxOffersPerDay must be between 0 and {MaxOffersPerDayCeiling}.");
        Check(o.MinMessagesBetweenOffers >= MinMessagesBetweenOffersFloor, $"MinMessagesBetweenOffers must be >= {MinMessagesBetweenOffersFloor}.");
        Check(o.WinBackMinIntervalDays >= WinBackMinIntervalDaysFloor, $"WinBackMinIntervalDays must be >= {WinBackMinIntervalDaysFloor}.");
        Check(o.ProtectedLockDays >= ProtectedLockDaysFloor, $"ProtectedLockDays must be >= {ProtectedLockDaysFloor}.");
        Check(o.ReturningLockDays >= ReturningLockDaysFloor, $"ReturningLockDays must be >= {ReturningLockDaysFloor}.");
        Check(o.SelfLimitRaiseWaitDays >= SelfLimitRaiseWaitDaysFloor, $"SelfLimitRaiseWaitDays must be >= {SelfLimitRaiseWaitDaysFloor}.");
        Check(o.MaxRepliesPerDay is > 0 and <= MaxRepliesPerDayCeiling, $"MaxRepliesPerDay must be between 1 and {MaxRepliesPerDayCeiling}.");
        Check(o.MaxRepliesPerTenMinutes is > 0 and <= MaxRepliesPerTenMinutesCeiling, $"MaxRepliesPerTenMinutes must be between 1 and {MaxRepliesPerTenMinutesCeiling}.");
        Check(o.ProactiveWindowStartHour >= EarliestProactiveHour && o.ProactiveWindowEndHour <= LatestProactiveHour && o.ProactiveWindowStartHour < o.ProactiveWindowEndHour, $"Proactive window must sit within {EarliestProactiveHour}:00–{LatestProactiveHour}:00.");
        Check(o.Safewords.Count > 0 && o.Safewords.All(s => !string.IsNullOrWhiteSpace(s)), "At least one safeword is required.");

        return problems;
    }
}

public sealed class SafetyConfigurationException(IReadOnlyList<string> problems)
    : Exception("Wellbeing settings are looser than the built-in safety limits: " + string.Join(" ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}
