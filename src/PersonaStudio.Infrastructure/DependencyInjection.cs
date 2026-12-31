using Amazon.BedrockRuntime;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.SageMakerRuntime;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Application.Characters;
using PersonaStudio.Application.Generation;
using PersonaStudio.Application.Messaging;
using PersonaStudio.Domain.Common;
using PersonaStudio.Infrastructure.Generation;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Infrastructure.Providers;
using PersonaStudio.Infrastructure.Storage;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Infrastructure;

public enum ProviderMode
{
    /// <summary>Mock providers and in-memory stores; no cloud accounts needed (demo mode).</summary>
    Mock = 1,

    /// <summary>Real storage and providers.</summary>
    Real = 2,
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Azure Blob connection string (Azurite locally). SFW media only.</summary>
    public string? SfwBlobConnectionString { get; set; }

    /// <summary>Blob service URI for managed-identity access in Azure, used when no connection string is set.</summary>
    public Uri? SfwBlobServiceUri { get; set; }

    public string SfwContainer { get; set; } = "sfw-media";

    /// <summary>Storage queue that wakes the generation worker (same account as the SFW blobs).</summary>
    public string WakeQueue { get; set; } = "generation-jobs";

    /// <summary>S3 endpoint override (MinIO locally); empty for AWS.</summary>
    public string? NsfwS3ServiceUrl { get; set; }

    public string NsfwS3Region { get; set; } = "ca-central-1";

    public string NsfwS3Bucket { get; set; } = "persona-studio-nsfw";

    public string? NsfwS3AccessKey { get; set; }

    public string? NsfwS3SecretKey { get; set; }
}

/// <summary>Which provider mode the app started in (the UI shows a demo banner in mock mode).</summary>
public sealed record ProviderModeInfo(ProviderMode Mode)
{
    public bool IsDemo => Mode == ProviderMode.Mock;
}

public static class DependencyInjection
{
    public static IServiceCollection AddPersonaStudioCore(this IServiceCollection services, IConfiguration configuration)
    {
        var mode = configuration.GetValue("Providers:Mode", ProviderMode.Mock);

        services.AddSingleton(TimeProvider.System);

        // Wellbeing settings are validated against the compiled-in limits; invalid config fails startup.
        var wellbeing = configuration.GetSection(WellbeingOptions.SectionName).Get<WellbeingOptions>() ?? new WellbeingOptions();
        services.AddSingleton(wellbeing);
        services.AddSingleton<WellbeingPolicyEngine>();

        // Factory for Blazor components and background services; scoped context for everything else.
        services.AddDbContextFactory<PersonaStudioDbContext>(
            options => options.UseSqlServer(configuration.GetConnectionString("PersonaStudio")
                                            ?? throw new InvalidOperationException("Connection string 'PersonaStudio' is missing.")),
            ServiceLifetime.Scoped);
        services.AddScoped<IAuditLog, EfAuditLog>();
        services.AddScoped<IKillSwitch, EfKillSwitch>();
        services.AddScoped<MessageDispatcher>();
        services.AddScoped<SemanticPromptClassifier>();
        services.AddScoped<CharacterWizard>();
        services.AddScoped<GenerationPipeline>();
        services.AddScoped<ContentStudio>();
        services.AddSingleton(new ProviderModeInfo(mode));

        if (mode == ProviderMode.Mock)
        {
            AddMocks(services);
        }
        else
        {
            AddReal(services, configuration);
        }

        return services;
    }

    private static void AddMocks(IServiceCollection services)
    {
        services.AddSingleton<IImageGenerationProvider, MockImageGenerationProvider>();
        services.AddSingleton<IChatModelProvider, MockChatModelProvider>();
        services.AddSingleton<IMediaStoreRouter>(new MediaStoreRouter(new InMemoryMediaStore(), new InMemoryMediaStore()));
        services.AddSingleton<IGenerationWakeup, PollingWakeup>();
        services.AddSingleton<ISensitiveTextStore, InMemorySensitiveTextStore>();
        foreach (var platform in Enum.GetValues<Platform>())
        {
            services.AddSingleton<IPlatformAdapter>(sp => new MockPlatformAdapter(platform, sp.GetRequiredService<ILogger<MockPlatformAdapter>>()));
        }
    }

    private static void AddReal(IServiceCollection services, IConfiguration configuration)
    {
        var storage = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();

        var s3Config = new AmazonS3Config { RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(storage.NsfwS3Region) };
        if (!string.IsNullOrEmpty(storage.NsfwS3ServiceUrl))
        {
            s3Config.ServiceURL = storage.NsfwS3ServiceUrl;
            s3Config.ForcePathStyle = true;
        }

        // One bucket-scoped IAM user for S3 and the GPU endpoint (infra/README.md); the default AWS
        // credential chain when no key is configured.
        AWSCredentials? credentials = storage.NsfwS3AccessKey is { Length: > 0 } key ? new BasicAWSCredentials(key, storage.NsfwS3SecretKey) : null;
        IAmazonS3 s3 = credentials is null ? new AmazonS3Client(s3Config) : new AmazonS3Client(credentials, s3Config);

        var blobContainer = storage switch
        {
            { SfwBlobConnectionString: { Length: > 0 } cs } => new BlobContainerClient(cs, storage.SfwContainer),
            { SfwBlobServiceUri: { } uri } => new BlobServiceClient(uri, new DefaultAzureCredential()).GetBlobContainerClient(storage.SfwContainer),
            _ => throw new InvalidOperationException("Set Storage:SfwBlobConnectionString (local) or Storage:SfwBlobServiceUri (Azure)."),
        };

        // Wake channel for the generation worker, in the SFW storage account: queue endpoint next to the blob one.
        var wakeQueue = storage switch
        {
            { SfwBlobConnectionString: { Length: > 0 } cs } => new QueueClient(cs, storage.WakeQueue),
            { SfwBlobServiceUri: { } uri } => new QueueClient(
                new Uri(new Uri(uri.ToString().Replace(".blob.", ".queue.", StringComparison.Ordinal)), storage.WakeQueue), new DefaultAzureCredential()),
            _ => throw new InvalidOperationException("Set Storage:SfwBlobConnectionString (local) or Storage:SfwBlobServiceUri (Azure)."),
        };
        services.AddSingleton<IGenerationWakeup>(sp => new StorageQueueWakeup(wakeQueue, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<StorageQueueWakeup>>()));

        services.AddSingleton(s3);
        services.AddSingleton<IMediaStoreRouter>(new MediaStoreRouter(new AzureBlobMediaStore(blobContainer), new S3MediaStore(s3, storage.NsfwS3Bucket)));
        services.AddSingleton<ISensitiveTextStore>(new S3SensitiveTextStore(s3, storage.NsfwS3Bucket));

        var chat = configuration.GetSection(ChatModelOptions.SectionName).Get<ChatModelOptions>() ?? new ChatModelOptions();
        services.AddSingleton(chat);
        if (string.Equals(chat.Provider, "Bedrock", StringComparison.OrdinalIgnoreCase))
        {
            var chatRegion = Amazon.RegionEndpoint.GetBySystemName(chat.Region);
            IAmazonBedrockRuntime bedrock = credentials is null ? new AmazonBedrockRuntimeClient(chatRegion) : new AmazonBedrockRuntimeClient(credentials, chatRegion);
            services.AddSingleton<IChatModelProvider>(new BedrockChatProvider(bedrock, chat));
        }
        else
        {
            services.AddHttpClient<IChatModelProvider, OpenAiCompatibleChatProvider>();
        }

        // GPU provider (ADR-0004, ADR-0011). "Mock" keeps generation fake while storage is real.
        var gpu = configuration.GetSection(GpuOptions.SectionName).Get<GpuOptions>() ?? new GpuOptions();
        if (string.Equals(gpu.Provider, "SageMaker", StringComparison.OrdinalIgnoreCase))
        {
            var region = Amazon.RegionEndpoint.GetBySystemName(gpu.Region);
            IAmazonSageMakerRuntime runtime = credentials is null ? new AmazonSageMakerRuntimeClient(region) : new AmazonSageMakerRuntimeClient(credentials, region);
            services.AddSingleton<IImageGenerationProvider>(new SageMakerImageProvider(runtime, s3, storage.NsfwS3Bucket, gpu));
        }
        else
        {
            services.AddSingleton<IImageGenerationProvider, MockImageGenerationProvider>();
        }

        // Platform adapters (ADR-0007) arrive in Phases 3–4; until then publishing stays on mocks / export mode.
        foreach (var platform in Enum.GetValues<Platform>())
        {
            services.AddSingleton<IPlatformAdapter>(sp => new MockPlatformAdapter(platform, sp.GetRequiredService<ILogger<MockPlatformAdapter>>()));
        }
    }
}
