using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Application.Abstractions;

/// <summary>
/// Where the GPU job uploads one output image (ADR-0003, PRD §13.3). The NSFW target is always present:
/// the classifier on the GPU worker sends anything NSFW or uncertain there. The SFW target is only given
/// for items planned as SFW.
/// </summary>
public sealed record ImageOutputTarget(int Index, string? SfwKey, Uri? SfwUploadUrl, string NsfwKey, Uri NsfwUploadUrl);

/// <summary>A ComfyUI job in a provider-neutral format (ADR-0004). See /workflows/README.md.</summary>
public sealed record ImageJob(
    Guid RunId,
    string WorkflowName,
    IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyList<ImageOutputTarget> Outputs,
    ContentRating TargetRating);

public enum ImageJobStatus
{
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
}

/// <summary>One uploaded image and what the classifiers on the GPU worker found (PRD §7.5).</summary>
public sealed record ImageOutput(
    int Index,
    bool StoredInNsfwStore,
    string StorageKey,
    ContentRating ClassifiedRating,
    bool RatingUncertain,
    bool FaceDetected,
    IReadOnlyList<double> FaceAgeEstimates,
    int Width,
    int Height,
    bool LooksBlank);

public sealed record ImageJobResult(string JobId, ImageJobStatus Status, IReadOnlyList<ImageOutput> Outputs, string? Error);

public interface IImageGenerationProvider
{
    string Name { get; }

    Task<string> SubmitAsync(ImageJob job, CancellationToken cancellationToken);

    Task<ImageJobResult> GetResultAsync(string jobId, CancellationToken cancellationToken);
}

/// <summary>Which job a chat model is used for; each role can use a different model (ADR-0006).</summary>
public enum ChatModelRole
{
    PersonaChat = 1,
    SafetyClassifier = 2,
    Extraction = 3,
    Judge = 4,

    /// <summary>Drafting profiles in the character wizard (PRD §6.12).</summary>
    Drafting = 5,
}

public sealed record ChatTurn(string Role, string Content);

public interface IChatModelProvider
{
    Task<string> CompleteAsync(ChatModelRole role, IReadOnlyList<ChatTurn> conversation, CancellationToken cancellationToken);
}

[Flags]
public enum PlatformCapabilities
{
    None = 0,
    Publish = 1 << 0,
    ReadMessages = 1 << 1,
    SendMessage = 1 << 2,
    SendPaidMedia = 1 << 3,
    ReadEarnings = 1 << 4,
    Webhooks = 1 << 5,
}

public sealed record PlatformSendResult(bool Succeeded, string? PlatformMessageId, string? Error);

/// <summary>
/// A platform connection (ADR-0007). Every send method takes a <see cref="PolicyCleared{T}"/>:
/// there is no way to reach a fan with raw text (ADR-0008, enforced by architecture tests).
/// </summary>
public interface IPlatformAdapter
{
    Platform Platform { get; }

    PlatformCapabilities Capabilities { get; }

    Task<PlatformSendResult> SendMessageAsync(PolicyCleared<OutboundMessage> message, CancellationToken cancellationToken);

    Task<PlatformSendResult> SendOfferAsync(PolicyCleared<SalesOffer> offer, CancellationToken cancellationToken);

    Task<PlatformSendResult> PublishAsync(PolicyCleared<PublishRequest> request, CancellationToken cancellationToken);
}

public enum MediaStoreKind
{
    AzureBlob = 1,
    S3 = 2,
    InMemory = 3,
}

/// <summary>Image storage. SFW goes to Azure Blob, NSFW to S3 (ADR-0003).</summary>
public interface IMediaStore
{
    MediaStoreKind Kind { get; }

    Task<Uri> CreateUploadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken);

    Task<Uri> CreateReadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken);

    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public interface IMediaStoreRouter
{
    /// <summary>The store for a rating. Unsure ratings must be passed as NSFW (fail-safe).</summary>
    IMediaStore For(ContentRating rating);
}

/// <summary>NSFW text storage in S3; SQL keeps only the reference (ADR-0003).</summary>
public interface ISensitiveTextStore
{
    Task<SensitiveTextRef> PutAsync(string text, ContentRating rating, string safeSummary, CancellationToken cancellationToken);

    Task<string> GetAsync(SensitiveTextRef reference, CancellationToken cancellationToken);

    Task DeleteAsync(SensitiveTextRef reference, CancellationToken cancellationToken);
}

public interface IKillSwitch
{
    Task<Domain.Operations.KillSwitchState> GetAsync(CancellationToken cancellationToken);
}
