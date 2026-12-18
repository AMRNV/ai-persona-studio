using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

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

public enum ContentPurpose
{
    /// <summary>For a platform: goes through approval, scheduling and the publish policy.</summary>
    Publish = 1,

    /// <summary>Internal reference sheet for LoRA training (PRD §6.12). Never published.</summary>
    ReferenceSheet = 2,
}

/// <summary>
/// One planned piece of content (single image or a PPV set — a set counts as one item, PRD §7.8).
/// Nothing is published without operator approval (PRD G3).
/// </summary>
public sealed class ContentItem : Entity
{
    /// <summary>Automatic retries of a failed GPU job before the operator has to ask again.</summary>
    public const int MaxAutomaticAttempts = 3;

    private static readonly Dictionary<ContentState, ContentState[]> AllowedTransitions = new()
    {
        [ContentState.Planned] = [ContentState.Generating, ContentState.Rejected],
        [ContentState.Generating] = [ContentState.InReview, ContentState.Planned],
        [ContentState.InReview] = [ContentState.Approved, ContentState.Rejected, ContentState.Planned],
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

    public Guid? RecipeId { get; private set; }

    public ContentPurpose Purpose { get; private set; } = ContentPurpose.Publish;

    /// <summary>Null for reference sheets, which are never published.</summary>
    public Platform? TargetPlatform { get; private set; }

    /// <summary>Target rating from recipe and platform; Instagram is always SFW (PRD §13.3).</summary>
    public ContentRating Rating { get; private set; }

    public ContentState State { get; private set; } = ContentState.Planned;

    public DateTimeOffset PlannedFor { get; private set; }

    public string? ApprovedBy { get; private set; }

    public DateTimeOffset? ApprovedAt { get; private set; }

    public string? RejectionReason { get; private set; }

    public decimal? PriceCad { get; private set; }

    /// <summary>Set when the operator asks for generation; the worker picks these up.</summary>
    public DateTimeOffset? GenerationRequestedAt { get; private set; }

    public int GenerationAttempts { get; private set; }

    /// <summary>Notes for the next generation ("hands again, keep the hoodie").</summary>
    public string? OperatorNotes { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>SFW caption draft.</summary>
    public string? Caption { get; private set; }

    /// <summary>NSFW caption, stored in S3 (PRD §13.3).</summary>
    public SensitiveTextRef? CaptionRef { get; private set; }

    public static ContentItem Plan(Guid characterId, Recipe recipe, Platform platform, DateTimeOffset plannedFor, decimal? priceCad = null)
    {
        if (!recipe.IsActive)
        {
            throw new DomainRuleException("The recipe is inactive.");
        }

        if (recipe.ContentType == ContentType.ReferenceSheet)
        {
            throw new DomainRuleException("Reference-sheet recipes are planned with PlanReferenceSheet.");
        }

        if (!recipe.Targets(platform))
        {
            throw new DomainRuleException($"Recipe {recipe.Name} doesn't target {platform}.");
        }

        var item = Plan(characterId, recipe.Name, platform, recipe.Rating, plannedFor, priceCad);
        item.RecipeId = recipe.Id;
        return item;
    }

    public static ContentItem PlanReferenceSheet(Guid characterId, Recipe recipe, DateTimeOffset plannedFor)
    {
        if (recipe.ContentType != ContentType.ReferenceSheet)
        {
            throw new DomainRuleException("Use a reference-sheet recipe.");
        }

        return new ContentItem
        {
            CharacterId = characterId,
            RecipeId = recipe.Id,
            RecipeName = recipe.Name,
            Purpose = ContentPurpose.ReferenceSheet,
            Rating = recipe.Rating,
            PlannedFor = plannedFor,
        };
    }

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

    public void RequestGeneration(DateTimeOffset at, string? notes = null)
    {
        if (State != ContentState.Planned)
        {
            throw new DomainRuleException("Only planned content can be sent to generation.");
        }

        GenerationRequestedAt = at;
        OperatorNotes = string.IsNullOrWhiteSpace(notes) ? OperatorNotes : notes.Trim();
        GenerationAttempts = 0;
        LastError = null;
    }

    public void StartGenerating()
    {
        MoveTo(ContentState.Generating);
        GenerationAttempts++;
    }

    /// <summary>GPU job failed: back to Planned; retried automatically up to <see cref="MaxAutomaticAttempts"/>.</summary>
    public void GenerationFailed(string error)
    {
        MoveTo(ContentState.Planned);
        LastError = error;
        if (GenerationAttempts >= MaxAutomaticAttempts)
        {
            GenerationRequestedAt = null;
        }
    }

    /// <summary>Generation couldn't start (missing recipe, unlicensed model, classifier down): stays Planned.</summary>
    public void CancelGenerationRequest(string reason)
    {
        if (State != ContentState.Planned)
        {
            throw new DomainRuleException("Only planned content has a pending generation request.");
        }

        GenerationRequestedAt = null;
        LastError = reason;
    }

    /// <summary>A safety layer refused the prompt: the item is rejected and the prompt isn't kept (PRD §13.3).</summary>
    public void BlockAtPrompt(string reason)
    {
        MoveTo(ContentState.Rejected);
        GenerationRequestedAt = null;
        RejectionReason = reason;
    }

    public void SetCaption(string? caption, SensitiveTextRef? captionRef)
    {
        if (Rating == ContentRating.Nsfw && !string.IsNullOrWhiteSpace(caption))
        {
            throw new DomainRuleException("NSFW captions are stored in sensitive storage.");
        }

        if (Rating == ContentRating.Sfw && captionRef is not null)
        {
            throw new DomainRuleException("SFW captions are stored as plain text.");
        }

        Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        CaptionRef = captionRef;
    }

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

    /// <summary>From the review queue: generate again with the operator's notes.</summary>
    public void Regenerate(DateTimeOffset at, string? notes)
    {
        MoveTo(ContentState.Planned);
        RequestGeneration(at, notes);
    }

    public void Schedule(DateTimeOffset at)
    {
        if (Purpose != ContentPurpose.Publish)
        {
            throw new DomainRuleException("Reference sheets are never published.");
        }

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
        if (TargetPlatform == Platform.Instagram && State is not (ContentState.Rejected or ContentState.Published))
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
