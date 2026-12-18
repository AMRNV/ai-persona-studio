using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Domain.Money;
using PersonaStudio.Domain.Operations;
using PersonaStudio.Safety.Detection;

namespace PersonaStudio.Safety.Policy;

public sealed record MessageContext(
    Person Person,
    Fan Fan,
    bool CharacterActive,
    KillSwitchState KillSwitch,
    int RepliesToday,
    int RepliesLastTenMinutes,
    string CharacterTimeZoneId);

public sealed record OfferContext(
    Person Person,
    Fan Fan,
    bool CharacterActive,
    KillSwitchState KillSwitch,
    IReadOnlyCollection<Transaction> PersonTransactions,
    int OffersToPersonToday,
    int MessagesSinceLastOffer,
    DateTimeOffset? LastWinBackAt,
    InboundAssessment? LastInbound,
    bool ReferredCharacterActive = true);

public sealed record PublishContext(bool CharacterActive, KillSwitchState KillSwitch, IReadOnlyCollection<string> ActiveBrandDealTerms);

public sealed record PromptCheck(bool IsAllowed, IReadOnlyList<BannedMatch> Matches);

/// <summary>
/// The wellbeing and safety gate (PRD §9, §10, ADR-0008). Deterministic: it never depends on an LLM
/// behaving. Every outbound message, sales offer and publication goes through here; adapters only
/// accept the <see cref="PolicyCleared{T}"/> it produces.
/// </summary>
public sealed class WellbeingPolicyEngine
{
    private readonly WellbeingOptions _options;
    private readonly TimeProvider _time;
    private readonly BannedTermFilter _bannedTerms;

    public WellbeingPolicyEngine(WellbeingOptions options, TimeProvider time)
    {
        var problems = SafetyLimits.Validate(options);
        if (problems.Count > 0)
        {
            throw new SafetyConfigurationException(problems);
        }

        _options = options;
        _time = time;
        _bannedTerms = new BannedTermFilter(options.AdditionalBannedTerms);
        Inbound = new InboundAnalyzer(options.Safewords);
        Standing = new Standing.StandingRules(options, time);
        Niches = new Content.NicheGate(_bannedTerms, time);
        Images = new Content.ImageSafetyGate(time);
    }

    /// <summary>The niche safety gate (PRD §6.11).</summary>
    public Content.NicheGate Niches { get; }

    /// <summary>Safety layer 3: output image checks (PRD §9.1).</summary>
    public Content.ImageSafetyGate Images { get; }

    public InboundAnalyzer Inbound { get; }

    public Standing.StandingRules Standing { get; }

    /// <summary>Safety layer 1 for positive prompts, captions, niche definitions and custom requests.</summary>
    public PromptCheck CheckPrompt(string positivePrompt, IReadOnlyCollection<string>? activeBrandDealTerms = null)
    {
        var matches = _bannedTerms.Find(positivePrompt, activeBrandDealTerms);
        return new PromptCheck(matches.Count == 0, matches);
    }

    public PolicyDecision<OutboundMessage> EvaluateMessage(OutboundMessage message, MessageContext ctx)
    {
        var now = _time.GetUtcNow();
        var violations = new List<PolicyViolation>();
        var isSafetyNotice = message.Kind == MessageKind.SafetyNotice;

        if (!isSafetyNotice)
        {
            CommonGates(violations, ctx.KillSwitch, message.CharacterId, ctx.CharacterActive || message.Kind == MessageKind.Goodbye);

            switch (ctx.Person.Standing)
            {
                case FanStanding.MinorBlocked:
                    violations.Add(new(ViolationCodes.MinorBlocked, "Possible minor: only safety notices may be sent."));
                    break;
                case FanStanding.Graduated when message.Kind != MessageKind.Reply:
                    violations.Add(new(ViolationCodes.Graduated, "Graduated fans are never contacted first."));
                    break;
            }

            if (message.Kind == MessageKind.Reply)
            {
                if (ctx.RepliesToday >= _options.MaxRepliesPerDay || ctx.RepliesLastTenMinutes >= _options.MaxRepliesPerTenMinutes)
                {
                    violations.Add(new(ViolationCodes.RateLimit, "Per-fan reply limit reached; sign off in voice and resume tomorrow."));
                }
            }

            if (message.IsProactive && !IsFanDaytime(ctx.Person, ctx.CharacterTimeZoneId, now))
            {
                violations.Add(new(ViolationCodes.OutsideDaytime, "Proactive messages only go out in the fan's daytime."));
            }

            foreach (var m in DarkPatternDetector.Scan(message.Text, salesContext: message.Kind == MessageKind.MassMessage))
            {
                violations.Add(new(ViolationCodes.DarkPattern, $"{m.Kind}: \"{m.Excerpt}\""));
            }

            AddBannedTerms(violations, message.Text, []);
        }

        if (message.Platform == Platform.Instagram && !InsideInstagramWindow(ctx.Fan, now))
        {
            violations.Add(new(ViolationCodes.InstagramWindow, "Instagram only allows messages within 24 hours of the fan's last message."));
        }

        return Decide(message, violations, now);
    }

    public PolicyDecision<SalesOffer> EvaluateOffer(SalesOffer offer, OfferContext ctx)
    {
        var now = _time.GetUtcNow();
        var violations = new List<PolicyViolation>();

        CommonGates(violations, ctx.KillSwitch, offer.CharacterId, ctx.CharacterActive);

        if (ctx.Person.IsSellingBlocked)
        {
            violations.Add(new(ViolationCodes.SellingBlocked, $"No selling to a fan whose standing is {ctx.Person.Standing}."));
        }

        if (ctx.LastInbound is { } inbound)
        {
            if (inbound.IsDistress)
            {
                violations.Add(new(ViolationCodes.DistressInConversation, "Never sell in reply to distress or emotional disclosures."));
            }

            if (inbound.Has(InboundSignals.Refusal))
            {
                violations.Add(new(ViolationCodes.PressureAfterNo, "The fan just said no."));
            }
        }

        if (offer.Kind != OfferKind.WinBack)
        {
            if (ctx.OffersToPersonToday >= _options.MaxOffersPerDay)
            {
                violations.Add(new(ViolationCodes.OfferFrequency, $"At most {_options.MaxOffersPerDay} offer(s) per person per day."));
            }

            if (ctx.MessagesSinceLastOffer < _options.MinMessagesBetweenOffers)
            {
                violations.Add(new(ViolationCodes.OfferFrequency, $"At least {_options.MinMessagesBetweenOffers} messages between offers."));
            }
        }
        else
        {
            if (ctx.Person.Standing != FanStanding.Lapsed)
            {
                violations.Add(new(ViolationCodes.WinBackInterval, "Win-backs only go to lapsed fans (never graduates or self-limited fans)."));
            }

            if (ctx.Person.SelfLimitCad is not null)
            {
                violations.Add(new(ViolationCodes.SelfLimit, "No win-backs to fans who set their own limit."));
            }

            if (ctx.LastWinBackAt is { } last && now - last < TimeSpan.FromDays(_options.WinBackMinIntervalDays))
            {
                violations.Add(new(ViolationCodes.WinBackInterval, $"At most one win-back per {_options.WinBackMinIntervalDays} days."));
            }

            if (offer.Platform == Platform.Instagram)
            {
                violations.Add(new(ViolationCodes.InstagramWindow, "Win-backs can't be sent on Instagram (proactive message)."));
            }
        }

        if (offer.Kind == OfferKind.Referral && (offer.ReferredCharacterId is null || !ctx.ReferredCharacterActive))
        {
            violations.Add(new(ViolationCodes.CharacterNotActive, "Referrals must point to an active character."));
        }

        if (offer.PriceCad > 0)
        {
            violations.AddRange(SpendingPolicy.Check(ctx.Person, ctx.PersonTransactions, offer.PriceCad, _options, now));
        }

        foreach (var m in DarkPatternDetector.Scan(offer.Text, salesContext: true))
        {
            violations.Add(new(ViolationCodes.DarkPattern, $"{m.Kind}: \"{m.Excerpt}\""));
        }

        AddBannedTerms(violations, offer.Text, []);

        if (offer.Platform == Platform.Instagram && !InsideInstagramWindow(ctx.Fan, now))
        {
            violations.Add(new(ViolationCodes.InstagramWindow, "Instagram only allows messages within 24 hours of the fan's last message."));
        }

        return Decide(offer, violations, now);
    }

    public PolicyDecision<PublishRequest> EvaluatePublish(PublishRequest request, PublishContext ctx)
    {
        var now = _time.GetUtcNow();
        var violations = new List<PolicyViolation>();

        CommonGates(violations, ctx.KillSwitch, request.CharacterId, ctx.CharacterActive);

        if (string.IsNullOrWhiteSpace(request.ApprovedBy))
        {
            violations.Add(new(ViolationCodes.NotApproved, "Nothing is published without operator approval."));
        }

        if (request.Platform == Platform.Instagram && request.Rating != ContentRating.Sfw)
        {
            violations.Add(new(ViolationCodes.InstagramNotSfw, "Instagram is SFW only."));
        }

        if (!request.AiLabelApplied || !request.C2paMetadataApplied)
        {
            violations.Add(new(ViolationCodes.MissingAiLabel, "Every post carries the AI label and C2PA metadata."));
        }

        if (request.IsBrandDeal && !(request.Caption.Contains("#ad", StringComparison.OrdinalIgnoreCase)
                                     && request.Caption.Contains("#aiinfluencer", StringComparison.OrdinalIgnoreCase)))
        {
            violations.Add(new(ViolationCodes.MissingAdDisclosure, "Brand-deal captions need #ad and #AIinfluencer."));
        }

        foreach (var m in DarkPatternDetector.Scan(request.Caption, salesContext: true))
        {
            violations.Add(new(ViolationCodes.DarkPattern, $"{m.Kind}: \"{m.Excerpt}\""));
        }

        AddBannedTerms(violations, request.Caption, ctx.ActiveBrandDealTerms);

        return Decide(request, violations, now);
    }

    /// <summary>The one-time "you've used half your budget" mention (PRD §10.1).</summary>
    public decimal BudgetUsedFraction(Person person, IReadOnlyCollection<Transaction> personTransactions) =>
        SpendingPolicy.BudgetUsedFraction(person, personTransactions, _options, _time.GetUtcNow());

    private static void CommonGates(List<PolicyViolation> violations, KillSwitchState killSwitch, Guid characterId, bool characterActive)
    {
        if (killSwitch.IsPaused(characterId))
        {
            violations.Add(new(ViolationCodes.KillSwitch, "Kill switch is on."));
        }

        if (!characterActive)
        {
            violations.Add(new(ViolationCodes.CharacterNotActive, "Character isn't active."));
        }
    }

    private void AddBannedTerms(List<PolicyViolation> violations, string text, IReadOnlyCollection<string> brandTerms)
    {
        foreach (var m in _bannedTerms.Find(text, brandTerms))
        {
            violations.Add(new(ViolationCodes.BannedTerm, $"{m.Category}: \"{m.Term}\""));
        }
    }

    private static bool InsideInstagramWindow(Fan fan, DateTimeOffset now) =>
        fan.LastInboundAt is { } last && now - last <= TimeSpan.FromHours(SafetyLimits.InstagramWindowHours);

    private bool IsFanDaytime(Person person, string characterTimeZoneId, DateTimeOffset now)
    {
        var zoneId = person.TimeZoneId ?? characterTimeZoneId;
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            zone = TimeZoneInfo.Utc;
        }

        var hour = TimeZoneInfo.ConvertTime(now, zone).Hour;
        return hour >= _options.ProactiveWindowStartHour && hour < _options.ProactiveWindowEndHour;
    }

    private static PolicyDecision<T> Decide<T>(T value, List<PolicyViolation> violations, DateTimeOffset now)
        where T : notnull =>
        violations.Count == 0
            ? PolicyDecision<T>.Allow(new PolicyCleared<T>(value, Guid.NewGuid(), now, ["all"]))
            : PolicyDecision<T>.Refuse(violations);
}
