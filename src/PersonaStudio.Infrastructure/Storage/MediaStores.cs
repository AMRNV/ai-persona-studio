using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Infrastructure.Storage;

/// <summary>SFW media in Azure Blob Storage, served through short-lived SAS URLs (ADR-0003).</summary>
public sealed class AzureBlobMediaStore(BlobContainerClient container) : IMediaStore
{
    public MediaStoreKind Kind => MediaStoreKind.AzureBlob;

    public Task<Uri> CreateUploadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        SasAsync(key, validFor, BlobSasPermissions.Create | BlobSasPermissions.Write, cancellationToken);

    public Task<Uri> CreateReadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        SasAsync(key, validFor, BlobSasPermissions.Read, cancellationToken);

    public async Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        await container.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: cancellationToken);

    private async Task<Uri> SasAsync(string key, TimeSpan validFor, BlobSasPermissions permissions, CancellationToken cancellationToken)
    {
        var blob = container.GetBlobClient(key);
        var expiresOn = DateTimeOffset.UtcNow.Add(validFor);

        // Shared key (Azurite locally).
        if (blob.CanGenerateSasUri)
        {
            return blob.GenerateSasUri(permissions, expiresOn);
        }

        // Managed identity in Azure: user-delegation SAS, so the account can disable shared keys.
        var service = container.GetParentBlobServiceClient();
        var delegationKey = await service.GetUserDelegationKeyAsync(DateTimeOffset.UtcNow.AddMinutes(-5), expiresOn, cancellationToken);
        var sas = new BlobSasBuilder(permissions, expiresOn)
        {
            BlobContainerName = container.Name,
            BlobName = key,
            Resource = "b",
        };
        return new BlobUriBuilder(blob.Uri) { Sas = sas.ToSasQueryParameters(delegationKey.Value, service.AccountName) }.ToUri();
    }
}

/// <summary>NSFW media in S3 (or MinIO locally), served through presigned URLs (ADR-0003).</summary>
public sealed class S3MediaStore(IAmazonS3 s3, string bucket) : IMediaStore
{
    public MediaStoreKind Kind => MediaStoreKind.S3;

    public async Task<Uri> CreateUploadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        new(await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = key, Verb = HttpVerb.PUT, Expires = DateTime.UtcNow.Add(validFor) }));

    public async Task<Uri> CreateReadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        new(await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = key, Verb = HttpVerb.GET, Expires = DateTime.UtcNow.Add(validFor) }));

    public async Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        await s3.DeleteObjectAsync(bucket, key, cancellationToken);
}

/// <summary>NSFW text in S3. SQL keeps only the reference (ADR-0003).</summary>
public sealed class S3SensitiveTextStore(IAmazonS3 s3, string bucket) : ISensitiveTextStore
{
    public async Task<SensitiveTextRef> PutAsync(string text, ContentRating rating, string safeSummary, CancellationToken cancellationToken)
    {
        var key = $"text/{Guid.NewGuid():N}.txt";
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = text, ContentType = "text/plain; charset=utf-8" }, cancellationToken);
        return SensitiveTextRef.Create(key, Hash(text), rating, safeSummary);
    }

    public async Task<string> GetAsync(SensitiveTextRef reference, CancellationToken cancellationToken)
    {
        using var response = await s3.GetObjectAsync(bucket, reference.StorageKey, cancellationToken);
        using var reader = new StreamReader(response.ResponseStream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    public async Task DeleteAsync(SensitiveTextRef reference, CancellationToken cancellationToken) =>
        await s3.DeleteObjectAsync(bucket, reference.StorageKey, cancellationToken);

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>In-memory stores for demo mode and tests.</summary>
public sealed class InMemoryMediaStore : IMediaStore
{
    public MediaStoreKind Kind => MediaStoreKind.InMemory;

    public Task<Uri> CreateUploadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"memory://upload/{Uri.EscapeDataString(key)}"));

    public Task<Uri> CreateReadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"memory://read/{Uri.EscapeDataString(key)}"));

    public Task DeleteAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class InMemorySensitiveTextStore : ISensitiveTextStore
{
    private readonly ConcurrentDictionary<string, string> _items = new(StringComparer.Ordinal);

    public Task<SensitiveTextRef> PutAsync(string text, ContentRating rating, string safeSummary, CancellationToken cancellationToken)
    {
        var key = $"text/{Guid.NewGuid():N}.txt";
        _items[key] = text;
        return Task.FromResult(SensitiveTextRef.Create(key, S3SensitiveTextStore.Hash(text), rating, safeSummary));
    }

    public Task<string> GetAsync(SensitiveTextRef reference, CancellationToken cancellationToken) =>
        Task.FromResult(_items[reference.StorageKey]);

    public Task DeleteAsync(SensitiveTextRef reference, CancellationToken cancellationToken)
    {
        _items.TryRemove(reference.StorageKey, out _);
        return Task.CompletedTask;
    }
}

/// <summary>Routes SFW to the SFW store and everything else to the NSFW store.</summary>
public sealed class MediaStoreRouter(IMediaStore sfwStore, IMediaStore nsfwStore) : IMediaStoreRouter
{
    public IMediaStore For(ContentRating rating) => rating == ContentRating.Sfw ? sfwStore : nsfwStore;
}
