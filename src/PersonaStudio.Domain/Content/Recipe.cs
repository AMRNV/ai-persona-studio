using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Domain.Content;

public enum ContentType
{
    FeedPost = 1,
    SubscriberPost = 2,
    PayPerViewPost = 3,
    PayPerViewMessage = 4,

    /// <summary>Internal: front/side/¾/body/tattoo views that become LoRA training references (PRD §6.12).</summary>
    ReferenceSheet = 5,
}

/// <summary>
/// A reusable prompt template for a content type, e.g. "GymMirrorSelfie" or "PpvSet8" (PRD §7.3).
/// NSFW templates are sensitive text and live in S3 (PRD §13.3).
/// </summary>
public sealed class Recipe : Entity
{
    public const int MaxImages = 12;

    private Recipe()
    {
    }

    public string Name { get; private set; } = string.Empty;

    public ContentType ContentType { get; private set; }

    /// <summary>SFW scene template ("mirror selfie at the gym, phone in hand").</summary>
    public string? PromptTemplate { get; private set; }

    /// <summary>Scene template for implied/explicit recipes, stored in S3.</summary>
    public SensitiveTextRef? SensitiveTemplate { get; private set; }

    /// <summary>Camera framing ("waist-up, vertical 4:5").</summary>
    public string Framing { get; private set; } = string.Empty;

    /// <summary>Outfit tags this recipe can use (empty = any of the right explicitness).</summary>
    public List<string> OutfitTags { get; private set; } = [];

    public List<string> LocationTags { get; private set; } = [];

    /// <summary>1 for a single image, more for a set (a set counts as one content item, PRD §7.8).</summary>
    public int ImageCount { get; private set; } = 1;

    public Explicitness Explicitness { get; private set; } = Explicitness.SfwOnly;

    public List<Platform> Platforms { get; private set; } = [];

    /// <summary>Versioned ComfyUI workflow file in /workflows, without extension.</summary>
    public string WorkflowName { get; private set; } = string.Empty;

    public bool IsActive { get; private set; } = true;

    public ContentRating Rating => Explicitness.ToRating();

    public static Recipe Create(
        string name,
        ContentType contentType,
        string? promptTemplate,
        SensitiveTextRef? sensitiveTemplate,
        string framing,
        IEnumerable<string> outfitTags,
        IEnumerable<string> locationTags,
        int imageCount,
        Explicitness explicitness,
        IEnumerable<Platform> platforms,
        string workflowName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainRuleException("A recipe needs a name.");
        }

        if (imageCount is < 1 or > MaxImages)
        {
            throw new DomainRuleException($"A recipe makes between 1 and {MaxImages} images.");
        }

        var nsfw = explicitness.ToRating() == ContentRating.Nsfw;
        if (nsfw && (sensitiveTemplate is null || !string.IsNullOrWhiteSpace(promptTemplate)))
        {
            throw new DomainRuleException("Implied or explicit recipes keep their template in sensitive storage only.");
        }

        if (!nsfw && (string.IsNullOrWhiteSpace(promptTemplate) || sensitiveTemplate is not null))
        {
            throw new DomainRuleException("SFW recipes need a plain prompt template.");
        }

        var platformList = platforms.Distinct().ToList();
        if (contentType != ContentType.ReferenceSheet && platformList.Count == 0)
        {
            throw new DomainRuleException("A recipe must target at least one platform.");
        }

        if (platformList.Contains(Platform.Instagram) && nsfw)
        {
            throw new DomainRuleException("Instagram recipes must be SFW.");
        }

        if (string.IsNullOrWhiteSpace(workflowName) || workflowName.IndexOfAny(['/', '\\', '.']) >= 0)
        {
            throw new DomainRuleException("Workflow name is a file name in /workflows without extension.");
        }

        return new Recipe
        {
            Name = name.Trim(),
            ContentType = contentType,
            PromptTemplate = promptTemplate?.Trim(),
            SensitiveTemplate = sensitiveTemplate,
            Framing = framing.Trim(),
            OutfitTags = Niches.Niche.Clean(outfitTags.Select(t => t.ToLowerInvariant())),
            LocationTags = Niches.Niche.Clean(locationTags.Select(t => t.ToLowerInvariant())),
            ImageCount = imageCount,
            Explicitness = explicitness,
            Platforms = platformList,
            WorkflowName = workflowName.Trim(),
        };
    }

    public bool Targets(Platform platform) => Platforms.Contains(platform);

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
