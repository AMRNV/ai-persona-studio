using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Domain.Library;

public enum GenerationRunStatus
{
    Submitted = 1,
    Succeeded = 2,
    Failed = 3,
}

/// <summary>
/// One GPU job for a content item, with every parameter needed to reproduce it (PRD §7.2, §9.3).
/// NSFW prompts are stored in S3; SQL keeps only the reference (PRD §13.3).
/// </summary>
public sealed class GenerationRun : Entity
{
    private GenerationRun()
    {
    }

    public Guid ContentItemId { get; private set; }

    public Guid CharacterId { get; private set; }

    public Guid AppearanceVersionId { get; private set; }

    public string Provider { get; private set; } = string.Empty;

    public string? JobId { get; private set; }

    public DateTimeOffset SubmittedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public GenerationRunStatus Status { get; private set; } = GenerationRunStatus.Submitted;

    public string? Error { get; private set; }

    public long Seed { get; private set; }

    public string BaseModelKey { get; private set; } = string.Empty;

    public List<string> LoraKeys { get; private set; } = [];

    public string WorkflowName { get; private set; } = string.Empty;

    public ContentRating TargetRating { get; private set; }

    public int ImageCount { get; private set; }

    /// <summary>SFW runs only.</summary>
    public string? PositivePrompt { get; private set; }

    /// <summary>SFW runs only.</summary>
    public string? NegativePrompt { get; private set; }

    /// <summary>NSFW runs only: positive and negative prompt, as JSON, in S3.</summary>
    public SensitiveTextRef? PromptRef { get; private set; }

    public Guid? WardrobeItemId { get; private set; }

    public Guid? LocationId { get; private set; }

    /// <summary>Visibility rule subject → shown in this run (soft rules relaxed or not, PRD §6.7).</summary>
    public Dictionary<string, bool> VisibilityDecisions { get; private set; } = [];

    /// <summary>Operator notes passed to a regeneration ("hands again, keep the hoodie").</summary>
    public string? OperatorNotes { get; private set; }

    public static GenerationRun Prepare(
        Guid contentItemId,
        Guid characterId,
        Guid appearanceVersionId,
        string provider,
        long seed,
        string baseModelKey,
        IEnumerable<string> loraKeys,
        string workflowName,
        ContentRating targetRating,
        int imageCount,
        string? positivePrompt,
        string? negativePrompt,
        SensitiveTextRef? promptRef,
        Guid? wardrobeItemId,
        Guid? locationId,
        IReadOnlyDictionary<string, bool> visibilityDecisions,
        string? operatorNotes,
        DateTimeOffset at)
    {
        var plain = positivePrompt is not null || negativePrompt is not null;
        if (targetRating == ContentRating.Nsfw && (plain || promptRef is null))
        {
            throw new DomainRuleException("NSFW prompts are stored in sensitive storage only.");
        }

        if (targetRating == ContentRating.Sfw && (positivePrompt is null || promptRef is not null))
        {
            throw new DomainRuleException("SFW runs store their prompt in plain text.");
        }

        if (imageCount < 1)
        {
            throw new DomainRuleException("A run makes at least one image.");
        }

        return new GenerationRun
        {
            ContentItemId = contentItemId,
            CharacterId = characterId,
            AppearanceVersionId = appearanceVersionId,
            Provider = provider,
            SubmittedAt = at,
            Seed = seed,
            BaseModelKey = baseModelKey,
            LoraKeys = [.. loraKeys],
            WorkflowName = workflowName,
            TargetRating = targetRating,
            ImageCount = imageCount,
            PositivePrompt = positivePrompt,
            NegativePrompt = negativePrompt,
            PromptRef = promptRef,
            WardrobeItemId = wardrobeItemId,
            LocationId = locationId,
            VisibilityDecisions = new Dictionary<string, bool>(visibilityDecisions, StringComparer.OrdinalIgnoreCase),
            OperatorNotes = operatorNotes,
        };
    }

    public void Submitted(string jobId)
    {
        if (JobId is not null)
        {
            throw new DomainRuleException("The run was already submitted.");
        }

        JobId = jobId;
    }

    public void Succeed(DateTimeOffset at)
    {
        EnsureOpen();
        Status = GenerationRunStatus.Succeeded;
        CompletedAt = at;
    }

    public void Fail(string error, DateTimeOffset at)
    {
        EnsureOpen();
        Status = GenerationRunStatus.Failed;
        Error = error.Length > 500 ? error[..500] : error;
        CompletedAt = at;
    }

    private void EnsureOpen()
    {
        if (Status != GenerationRunStatus.Submitted)
        {
            throw new DomainRuleException("The run is already finished.");
        }
    }
}
