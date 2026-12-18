using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Library;

public enum ImageDecision
{
    Pending = 1,
    Approved = 2,
    Rejected = 3,

    /// <summary>Stopped by a safety layer (e.g. a face estimated under 25). Can never be approved.</summary>
    Blocked = 4,
}

/// <summary>
/// One output image. SFW bytes live in Azure Blob, NSFW in S3; SQL holds the key, rating, QC results and
/// the operator's decision (PRD §7.7). Only the Safety assembly can block an image or change its rating.
/// </summary>
public sealed class GeneratedImage : Entity
{
    private GeneratedImage()
    {
    }

    public Guid GenerationRunId { get; private set; }

    public Guid ContentItemId { get; private set; }

    public Guid CharacterId { get; private set; }

    public int Index { get; private set; }

    public ContentRating Rating { get; private set; }

    public string StorageKey { get; private set; } = string.Empty;

    public bool StoredInNsfwStore { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>QC and safety flag codes, e.g. "rerated-nsfw", "face-visible".</summary>
    public List<string> QcFlags { get; private set; } = [];

    public ImageDecision Decision { get; private set; } = ImageDecision.Pending;

    public string? BlockReason { get; private set; }

    public string? DecisionBy { get; private set; }

    public DateTimeOffset? DecisionAt { get; private set; }

    /// <summary>Operator reasons: "wrong tattoo", "hands", "off-brand", "too similar" (PRD §7.6).</summary>
    public List<string> RejectionTags { get; private set; } = [];

    /// <summary>Tags for finding approved images in the library (PRD §16.6).</summary>
    public List<string> LibraryTags { get; private set; } = [];

    /// <summary>Rejected files are deleted after 30 days; metadata stays for tuning (PRD §7.7).</summary>
    public DateTimeOffset? FileDeletedAt { get; private set; }

    public bool IsInLibrary => Decision == ImageDecision.Approved && FileDeletedAt is null;

    public static GeneratedImage Record(GenerationRun run, Guid contentItemId, int index, string storageKey, bool storedInNsfwStore, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new DomainRuleException("An image needs a storage key.");
        }

        return new GeneratedImage
        {
            GenerationRunId = run.Id,
            ContentItemId = contentItemId,
            CharacterId = run.CharacterId,
            Index = index,
            StorageKey = storageKey,
            StoredInNsfwStore = storedInNsfwStore,
            Rating = storedInNsfwStore ? ContentRating.Nsfw : ContentRating.Sfw,
            CreatedAt = at,
        };
    }

    public void Approve(string by, DateTimeOffset at, IEnumerable<string> libraryTags)
    {
        if (Decision != ImageDecision.Pending)
        {
            throw new DomainRuleException(Decision == ImageDecision.Blocked
                ? "A blocked image can never be approved."
                : $"The image is already {Decision}.");
        }

        if (string.IsNullOrWhiteSpace(by))
        {
            throw new DomainRuleException("Approval needs the operator's name.");
        }

        Decision = ImageDecision.Approved;
        DecisionBy = by;
        DecisionAt = at;
        LibraryTags = Niches.Niche.Clean(libraryTags.Select(t => t.ToLowerInvariant()));
    }

    /// <summary>Rejects a pending image. On a blocked image it records the review; the block stays.</summary>
    public void Reject(string by, DateTimeOffset at, IEnumerable<string> tags)
    {
        if (Decision is ImageDecision.Approved or ImageDecision.Rejected)
        {
            throw new DomainRuleException($"The image is already {Decision}.");
        }

        if (Decision == ImageDecision.Pending)
        {
            Decision = ImageDecision.Rejected;
        }

        DecisionBy = by;
        DecisionAt = at;
        RejectionTags = Niches.Niche.Clean(tags);
    }

    public void SetLibraryTags(IEnumerable<string> tags)
    {
        if (Decision != ImageDecision.Approved)
        {
            throw new DomainRuleException("Only approved images are in the library.");
        }

        LibraryTags = Niches.Niche.Clean(tags.Select(t => t.ToLowerInvariant()));
    }

    public void MarkFileDeleted(DateTimeOffset at)
    {
        if (Decision == ImageDecision.Approved)
        {
            throw new DomainRuleException("Approved images stay in the library.");
        }

        FileDeletedAt = at;
    }

    internal void Flag(string code)
    {
        if (!QcFlags.Contains(code, StringComparer.Ordinal))
        {
            QcFlags.Add(code);
        }
    }

    internal void Block(string reason, DateTimeOffset at)
    {
        Flag(reason);
        Decision = ImageDecision.Blocked;
        BlockReason ??= reason;
        DecisionBy = "safety";
        DecisionAt = at;
    }

    internal void AutoReject(string code, DateTimeOffset at)
    {
        Flag(code);
        if (Decision == ImageDecision.Pending)
        {
            Decision = ImageDecision.Rejected;
            DecisionBy = "qc";
            DecisionAt = at;
            RejectionTags = [code];
        }
    }

    internal void RateNsfw() => Rating = ContentRating.Nsfw;
}
