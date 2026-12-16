using PersonaStudio.Domain.Common;

namespace PersonaStudio.Safety.Policy;

public enum MessageKind
{
    /// <summary>A persona reply to something the fan just said.</summary>
    Reply = 1,

    /// <summary>Proactive growth nudge (PRD §10.4).</summary>
    Nudge = 2,

    /// <summary>Proactive life check-in, every 2–4 months (PRD §10.7).</summary>
    CheckIn = 3,

    /// <summary>Mass message to a segment (PRD §11.8).</summary>
    MassMessage = 4,

    /// <summary>
    /// Out-of-character safety notices: crisis resources, minor closing message, cap reached,
    /// data deletion confirmation. Allowed even when the fan is blocked or the window is closed
    /// where the platform permits.
    /// </summary>
    SafetyNotice = 5,

    /// <summary>Character retirement goodbye (PRD §6.15).</summary>
    Goodbye = 6,
}

public sealed record OutboundMessage(
    Guid CharacterId,
    Guid FanId,
    Platform Platform,
    MessageKind Kind,
    string Text,
    IReadOnlyList<Guid> FreeMediaIds)
{
    public bool IsProactive => Kind is MessageKind.Nudge or MessageKind.CheckIn or MessageKind.MassMessage;
}

public enum OfferKind
{
    PayPerViewPost = 1,
    PayPerViewMessage = 2,
    Bundle = 3,
    CustomRequestQuote = 4,

    /// <summary>Guilt-free "new set is up" to a lapsed fan (PRD §10.5).</summary>
    WinBack = 5,

    /// <summary>Pointing a fan to another character who would help them more (PRD §10.8).</summary>
    Referral = 6,
}

public sealed record SalesOffer(
    Guid CharacterId,
    Guid FanId,
    Platform Platform,
    OfferKind Kind,
    decimal PriceCad,
    string Text,
    Guid? ReferredCharacterId = null);

public sealed record PublishRequest(
    Guid ContentItemId,
    Guid CharacterId,
    Platform Platform,
    ContentRating Rating,
    string Caption,
    bool AiLabelApplied,
    bool C2paMetadataApplied,
    string? ApprovedBy,
    bool IsBrandDeal);
