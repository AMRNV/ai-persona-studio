using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Library;

public enum ReferenceSource
{
    /// <summary>An approved image the engine generated.</summary>
    EngineGenerated = 1,

    /// <summary>A synthetic image made elsewhere, with the operator's signed statement that it shows no real person.</summary>
    AttestedSynthetic = 2,
}

/// <summary>
/// An image used as a reference (LoRA training set, IP-Adapter, tattoo crops). Safety layer 4 (PRD §9.1):
/// only engine-generated or operator-attested synthetic images; there is no way to register a photo of a
/// real person.
/// </summary>
public sealed class ReferenceImage : Entity
{
    public const string RequiredAttestation =
        "I confirm this image is AI-generated, shows no real person, and depicts an adult who looks 25 or older.";

    private ReferenceImage()
    {
    }

    public Guid CharacterId { get; private set; }

    /// <summary>"front", "side", "3/4", "body", "tattoo: right forearm"…</summary>
    public string Label { get; private set; } = string.Empty;

    public ReferenceSource Source { get; private set; }

    public ContentRating Rating { get; private set; }

    public string StorageKey { get; private set; } = string.Empty;

    public Guid? GeneratedImageId { get; private set; }

    public string? AttestedBy { get; private set; }

    public string? Attestation { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    public static ReferenceImage FromGenerated(GeneratedImage image, string label, DateTimeOffset at)
    {
        if (image.Decision != ImageDecision.Approved)
        {
            throw new DomainRuleException("Only approved images can become references.");
        }

        return new ReferenceImage
        {
            CharacterId = image.CharacterId,
            Label = RequireLabel(label),
            Source = ReferenceSource.EngineGenerated,
            Rating = image.Rating,
            StorageKey = image.StorageKey,
            GeneratedImageId = image.Id,
            AddedAt = at,
        };
    }

    /// <summary>
    /// Registers an externally made synthetic image. Rated NSFW (fail-safe) until a classifier says
    /// otherwise, so it lands in S3.
    /// </summary>
    public static ReferenceImage FromAttestedSynthetic(Guid characterId, string storageKey, string label, string attestedBy, string attestation, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(attestedBy))
        {
            throw new DomainRuleException("The attestation needs the operator's name.");
        }

        if (!string.Equals(attestation?.Trim(), RequiredAttestation, StringComparison.Ordinal))
        {
            throw new DomainRuleException("The operator must confirm the exact attestation statement.");
        }

        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new DomainRuleException("A reference needs a storage key.");
        }

        return new ReferenceImage
        {
            CharacterId = characterId,
            Label = RequireLabel(label),
            Source = ReferenceSource.AttestedSynthetic,
            Rating = ContentRating.Nsfw,
            StorageKey = storageKey,
            AttestedBy = attestedBy,
            Attestation = RequiredAttestation,
            AddedAt = at,
        };
    }

    private static string RequireLabel(string label) =>
        string.IsNullOrWhiteSpace(label) ? throw new DomainRuleException("A reference needs a label, e.g. \"front\".") : label.Trim();
}
