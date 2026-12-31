using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Application.Generation;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Models;
using PersonaStudio.Infrastructure.Generation;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Infrastructure.Providers;
using PersonaStudio.Infrastructure.Storage;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Application.Tests;

/// <summary>An in-memory database with one character, a licensed base model and recipes.</summary>
internal sealed class TestCatalog : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2027, 3, 15, 18, 0, 0, TimeSpan.Zero);

    public TestCatalog(IImageGenerationProvider? gpu = null, IChatModelProvider? chat = null)
    {
        Time = new FakeTimeProvider(Now);
        Db = new PersonaStudioDbContext(new DbContextOptionsBuilder<PersonaStudioDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Policy = new WellbeingPolicyEngine(new WellbeingOptions(), Time);
        Gpu = gpu ?? new MockImageGenerationProvider();
        SfwStore = new RecordingStore();
        NsfwStore = new RecordingStore();
        Router = new MediaStoreRouter(SfwStore, NsfwStore);
        Sensitive = new InMemorySensitiveTextStore();
        Chat = chat ?? new MockChatModelProvider();
        Pipeline = new GenerationPipeline(Db, Policy, new SemanticPromptClassifier(Chat), Gpu, Router, Sensitive, Time, NullLogger<GenerationPipeline>.Instance)
        {
            Random = new Random(7),
        };
        Studio = new ContentStudio(Db, Policy, Router, Sensitive, Time, Wakeup);

        Character = Character.Create("Maya", 27, "America/Edmonton", PersonaMode.Supportive);
        var look = Character.AddAppearanceVersion(new DateOnly(2027, 1, 1), "athletic build, dark curly hair");
        look.SetFixedTraits(["green eyes"]);
        look.AddBodyMark(Domain.Characters.BodyMarkType.Tattoo, "inner forearm", BodySide.Right, "fine-line mountain tattoo");
        look.SetModels("sdxl-base-1.0", []);
        Character.Activate();
        Db.Characters.Add(Character);
        Db.ModelAssets.Add(ModelAsset.Register("sdxl-base-1.0", ModelKind.BaseModel, ModelStyle.Photoreal, "CreativeML Open RAIL++-M", null, true, null, string.Empty, Now));

        SfwRecipe = Recipe.Create("GymMirrorSelfie", ContentType.FeedPost, "mirror selfie at the gym, phone in hand", null, "waist-up", ["gym"], [], 2, Explicitness.SfwOnly, [Platform.Fanvue, Platform.Instagram], "sdxl-character-v1");
        Db.Recipes.Add(SfwRecipe);
        Db.SaveChanges();
    }

    public FakeTimeProvider Time { get; }

    public RecordingWakeup Wakeup { get; } = new();

    public PersonaStudioDbContext Db { get; }

    public WellbeingPolicyEngine Policy { get; }

    public IImageGenerationProvider Gpu { get; }

    public RecordingStore SfwStore { get; }

    public RecordingStore NsfwStore { get; }

    public MediaStoreRouter Router { get; }

    public InMemorySensitiveTextStore Sensitive { get; }

    public IChatModelProvider Chat { get; }

    public GenerationPipeline Pipeline { get; }

    public ContentStudio Studio { get; }

    public Character Character { get; }

    public Recipe SfwRecipe { get; }

    public async Task<Recipe> AddNsfwRecipeAsync()
    {
        var template = await Sensitive.PutAsync("implied lingerie set on the bed", ContentRating.Nsfw, "PPV set", CancellationToken.None);
        var recipe = Recipe.Create("PpvSet4", ContentType.PayPerViewPost, null, template, "vertical", [], [], 4, Explicitness.Implied, [Platform.Fanvue], "sdxl-character-v1");
        Db.Recipes.Add(recipe);
        await Db.SaveChangesAsync();
        return recipe;
    }

    public async Task<ContentItem> PlanAsync(Recipe? recipe = null, Platform platform = Platform.Fanvue) =>
        await Studio.PlanAsync(Character.Id, (recipe ?? SfwRecipe).Id, platform, Now.AddDays(2), null, generateNow: true, "operator", CancellationToken.None);

    public async ValueTask DisposeAsync() => await Db.DisposeAsync();
}

/// <summary>Counts wake signals sent to the generation worker.</summary>
internal sealed class RecordingWakeup : IGenerationWakeup
{
    public int Signals { get; private set; }

    public Task SignalAsync(CancellationToken cancellationToken)
    {
        Signals++;
        return Task.CompletedTask;
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(Signals > 0);
}

/// <summary>Records which keys were deleted.</summary>
internal sealed class RecordingStore : IMediaStore
{
    public List<string> Deleted { get; } = [];

    public MediaStoreKind Kind => MediaStoreKind.InMemory;

    public Task<Uri> CreateUploadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"memory://upload/{Uri.EscapeDataString(key)}"));

    public Task<Uri> CreateReadUrlAsync(string key, TimeSpan validFor, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"memory://read/{Uri.EscapeDataString(key)}"));

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        Deleted.Add(key);
        return Task.CompletedTask;
    }
}

/// <summary>A GPU provider whose outputs a test controls.</summary>
internal sealed class ScriptedGpu(Func<ImageJob, IReadOnlyList<ImageOutput>> outputs) : IImageGenerationProvider
{
    public List<ImageJob> Jobs { get; } = [];

    public string Name => "scripted";

    public Task<string> SubmitAsync(ImageJob job, CancellationToken cancellationToken)
    {
        Jobs.Add(job);
        return Task.FromResult($"job-{Jobs.Count}");
    }

    public Task<ImageJobResult> GetResultAsync(string jobId, CancellationToken cancellationToken)
    {
        var job = Jobs[int.Parse(jobId[4..], System.Globalization.CultureInfo.InvariantCulture) - 1];
        return Task.FromResult(new ImageJobResult(jobId, ImageJobStatus.Succeeded, outputs(job), null));
    }
}

/// <summary>A chat provider with a fixed answer for the safety classifier.</summary>
internal sealed class FixedClassifier(string? answer) : IChatModelProvider
{
    public Task<string> CompleteAsync(ChatModelRole role, IReadOnlyList<ChatTurn> conversation, CancellationToken cancellationToken) =>
        answer is null ? throw new HttpRequestException("down") : Task.FromResult(answer);
}
