using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Content;

public enum ContentState
{
    Planned = 1,
    Generating = 2,
    InReview = 3,
    Approved = 4,
    Scheduled = 5,
    Published = 6,
    Rejected = 7,
}

/// <summary>
/// One planned piece of content (single image or a PPV set — a set counts as one item, PRD §7.8).
/// Nothing is published without operator approval (PRD G3).
/// </summary>
public sealed class ContentItem : Entity
{
    private static readonly Dictionary<ContentState, ContentState[]> AllowedTransitions = new()
    {
        [ContentState.Planned] = [ContentState.Generating],
        [ContentState.Generating] = [ContentState.InReview, ContentState.Planned],
        [ContentState.InReview] = [ContentState.Approved, ContentState.Rejected, ContentState.Generating],
        [ContentState.Approved] = [ContentState.Scheduled],
        [ContentState.Scheduled] = [ContentState.Published, ContentState.Approved],
        [ContentState.Published] = [],
        [ContentState.Rejected] = [],
    };

    private ContentItem()
    {
    }

    public Guid CharacterId { get; private set; }

    public string RecipeName { get; private set; } = string.Empty;

    public Platform TargetPlatform { get; private set; }

    /// <summary>Target rating from recipe and platform; Instagram is always SFW (PRD §13.3).</summary>
    public ContentRating Rating { get; private set; }

    public ContentState State { get; private set; } = ContentState.Planned;

    public DateTimeOffset PlannedFor { get; private set; }

    public string? ApprovedBy { get; private set; }

    public DateTimeOffset? ApprovedAt { get; private set; }

    public string? RejectionReason { get; private set; }

    public decimal? PriceCad { get; private set; }

    public static ContentItem Plan(Guid characterId, string recipeName, Platform platform, ContentRating rating, DateTimeOffset plannedFor, decimal? priceCad = null)
    {
        if (platform == Platform.Instagram && rating != ContentRating.Sfw)
        {
            throw new DomainRuleException("Instagram content must be SFW.");
        }

        if (priceCad is < 0)
        {
            throw new DomainRuleException("Price can't be negative.");
        }

        return new ContentItem
        {
            CharacterId = characterId,
            RecipeName = recipeName,
            TargetPlatform = platform,
            Rating = rating,
            PlannedFor = plannedFor,
            PriceCad = priceCad,
        };
    }

    public void StartGenerating() => MoveTo(ContentState.Generating);

    public void SubmitForReview() => MoveTo(ContentState.InReview);

    public void Approve(string operatorName, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(operatorName))
        {
            throw new DomainRuleException("Approval needs the operator's name.");
        }

        MoveTo(ContentState.Approved);
        ApprovedBy = operatorName;
        ApprovedAt = at;
    }

    public void Reject(string reason)
    {
        MoveTo(ContentState.Rejected);
        RejectionReason = reason;
    }

    public void Regenerate() => MoveTo(ContentState.Generating);

    public void Schedule(DateTimeOffset at)
    {
        MoveTo(ContentState.Scheduled);
        PlannedFor = at;
    }

    public void MarkPublished() => MoveTo(ContentState.Published);

    /// <summary>
    /// The automatic classifier found the output more explicit than planned: re-rate as NSFW (fail-safe).
    /// An Instagram item that turns out NSFW can't be published there and is rejected.
    /// </summary>
    public void ReRateAsNsfw()
    {
        Rating = ContentRating.Nsfw;
        if (TargetPlatform == Platform.Instagram && State != ContentState.Rejected)
        {
            State = ContentState.Rejected;
            RejectionReason = "Output classified NSFW; Instagram is SFW only.";
        }
    }

    private void MoveTo(ContentState next)
    {
        if (!AllowedTransitions[State].Contains(next))
        {
            throw new DomainRuleException($"Content can't move from {State} to {next}.");
        }

        State = next;
    }
}
