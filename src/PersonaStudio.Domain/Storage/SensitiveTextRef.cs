using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Storage;

/// <summary>
/// Pointer to NSFW text stored in S3 (ADR-0003). SQL only ever holds the key, a hash, the rating
/// and a non-explicit summary.
/// </summary>
public sealed record SensitiveTextRef(string StorageKey, string Sha256, ContentRating Rating, string SafeSummary)
{
    public static SensitiveTextRef Create(string storageKey, string sha256, ContentRating rating, string safeSummary)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new DomainRuleException("Storage key is required.");
        }

        if (sha256.Length != 64)
        {
            throw new DomainRuleException("Expected a hex SHA-256 hash.");
        }

        return new SensitiveTextRef(storageKey, sha256, rating, safeSummary);
    }
}
