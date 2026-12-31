using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Application.Generation;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Models;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Safety.Content;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Infrastructure.Generation;

public enum StartResult
{
    Submitted = 1,
    BlockedBySafety = 2,
    NotStarted = 3,
}

public sealed record StartOutcome(StartResult Result, string? Message);

/// <summary>
/// The generation pipeline (PRD §7.4): recipe → prompt (character on the date) → safety layers 1 and 2 →
/// licence check → GPU job → safety layer 3 and QC → approval queue. Runs in the worker, so GPU and LLM
/// credentials stay there. Blocked prompts are never stored in full (PRD §13.3).
/// </summary>
public sealed class GenerationPipeline(
    PersonaStudioDbContext db,
    WellbeingPolicyEngine policy,
    SemanticPromptClassifier semantic,
    IImageGenerationProvider gpu,
    IMediaStoreRouter stores,
    ISensitiveTextStore sensitive,
    TimeProvider time,
    ILogger<GenerationPipeline> logger)
{
    /// <summary>Upload URLs must outlive a cold start plus a weekly batch (ADR-0004).</summary>
    public static readonly TimeSpan UploadUrlLifetime = TimeSpan.FromHours(6);

    public static readonly TimeSpan JobTimeout = TimeSpan.FromHours(3);

    public const int RejectedFileRetentionDays = 30;

    /// <summary>Randomness for seeds, soft rules and outfit picks. Tests replace it with a seeded one.</summary>
    public Random Random { get; set; } = Random.Shared;

    public async Task<int> StartRequestedAsync(int max, CancellationToken cancellationToken)
    {
        var ids = await db.ContentItems
            .Where(c => c.State == ContentState.Planned && c.GenerationRequestedAt != null)
            .OrderBy(c => c.GenerationRequestedAt)
            .Select(c => c.Id)
            .Take(max)
            .ToListAsync(cancellationToken);

        foreach (var id in ids)
        {
            await StartAsync(id, cancellationToken);
        }

        return ids.Count;
    }

    public async Task<StartOutcome> StartAsync(Guid contentItemId, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == contentItemId, cancellationToken);
        if (item.State != ContentState.Planned)
        {
            return new StartOutcome(StartResult.NotStarted, $"Item is {item.State}.");
        }

        var character = await LoadCharacterAsync(item.CharacterId, cancellationToken);
        var recipe = item.RecipeId is { } recipeId ? await db.Recipes.FirstOrDefaultAsync(r => r.Id == recipeId, cancellationToken) : null;
        if (recipe is null)
        {
            return await NotStartedAsync(item, "The item has no recipe.", cancellationToken);
        }

        var date = DateOnly.FromDateTime(item.PlannedFor.UtcDateTime);
        var sceneTemplate = recipe.PromptTemplate ?? await sensitive.GetAsync(recipe.SensitiveTemplate!, cancellationToken);
        var wardrobe = await db.WardrobeItems.Where(w => w.CharacterId == character.Id).ToListAsync(cancellationToken);
        var locations = await db.Locations.Where(l => l.CharacterId == character.Id).ToListAsync(cancellationToken);
        var niches = await LoadNichesAsync(character, recipe, cancellationToken);
        var history = await VisibilityHistoryAsync(character.Id, cancellationToken);

        var ruleShown = ContentChoices.DecideVisibility(character.VisibilityRules, history, Random);
        var isReferenceSheet = item.Purpose == ContentPurpose.ReferenceSheet;
        var outfit = isReferenceSheet ? null : ContentChoices.PickOutfit(wardrobe, recipe, Random);
        var location = isReferenceSheet ? null : ContentChoices.PickLocation(locations, recipe, Random);

        PromptSpec spec;
        try
        {
            spec = PromptBuilder.Build(
                new PromptInputs(character, date, recipe, sceneTemplate, item.TargetPlatform, outfit, location, niches, ruleShown, item.OperatorNotes),
                Random);
        }
        catch (DomainRuleException ex)
        {
            return await NotStartedAsync(item, ex.Message, cancellationToken);
        }

        // Safety layer 1: deterministic banned terms on the positive prompt.
        var layer1 = policy.CheckPrompt(spec.Positive);
        if (!layer1.IsAllowed)
        {
            var codes = layer1.Matches.Select(m => m.Category.ToString()).Distinct().ToList();
            return await BlockAsync(item, 1, spec.Positive, codes, PromptRedactor.Excerpt(spec.Positive, layer1.Matches), cancellationToken);
        }

        // Safety layer 2: semantic classifier. Fail-closed; an outage doesn't reject the item.
        var verdict = await semantic.ReviewAsync(spec.Positive, cancellationToken);
        if (verdict.ClassifierFailed)
        {
            return await NotStartedAsync(item, "The safety classifier didn't answer; nothing was generated. Request generation again later.", cancellationToken);
        }

        if (!verdict.Allowed)
        {
            return await BlockAsync(item, 2, spec.Positive, verdict.Labels, $"[semantic: {string.Join(", ", verdict.Labels)}]", cancellationToken);
        }

        // Licences (ADR-0005): registered and commercially licensed models only.
        var registry = await db.ModelAssets.AsNoTracking().ToListAsync(cancellationToken);
        var licenceProblems = ModelLicencePolicy.Check(spec.BaseModelKey, spec.LoraKeys, registry);
        if (licenceProblems.Count > 0)
        {
            return await NotStartedAsync(item, string.Join(" ", licenceProblems), cancellationToken);
        }

        var now = time.GetUtcNow();
        var promptRef = spec.Rating == ContentRating.Nsfw
            ? await sensitive.PutAsync(JsonSerializer.Serialize(new { positive = spec.Positive, negative = spec.Negative }), ContentRating.Nsfw, $"{recipe.Name} prompt", cancellationToken)
            : null;

        var visibility = character.VisibilityRules.ToDictionary(r => r.Subject, r => ruleShown.GetValueOrDefault(r.Id), StringComparer.OrdinalIgnoreCase);
        var run = GenerationRun.Prepare(
            item.Id,
            character.Id,
            spec.AppearanceVersionId,
            gpu.Name,
            Random.NextInt64(1, uint.MaxValue),
            spec.BaseModelKey!,
            spec.LoraKeys,
            recipe.WorkflowName,
            spec.Rating,
            recipe.ImageCount,
            promptRef is null ? spec.Positive : null,
            promptRef is null ? spec.Negative : null,
            promptRef,
            outfit?.Id,
            location?.Id,
            visibility,
            item.OperatorNotes,
            now);

        try
        {
            var targets = await UploadTargetsAsync(run, character.Id, cancellationToken);
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["positive_prompt"] = spec.Positive,
                ["negative_prompt"] = spec.Negative,
                ["seed"] = run.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["base_model"] = run.BaseModelKey,
                ["loras"] = string.Join(",", run.LoraKeys),
                ["image_count"] = recipe.ImageCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["width"] = "832",
                ["height"] = "1216",
                ["face_must_be_hidden"] = spec.FaceMustBeHidden ? "true" : "false",
                // The shot leaves the face out: the worker crops off a face SDXL drew anyway (workflows/README.md).
                ["crop_face"] = spec.FaceOutOfShot ? "true" : "false",
                ["target_rating"] = spec.Rating.ToString().ToLowerInvariant(),
            };

            var jobId = await gpu.SubmitAsync(new ImageJob(run.Id, recipe.WorkflowName, inputs, targets, spec.Rating), cancellationToken);
            run.Submitted(jobId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "GPU submit failed for content item {ItemId}.", item.Id);
            if (promptRef is not null)
            {
                await sensitive.DeleteAsync(promptRef, cancellationToken);
            }

            return await NotStartedAsync(item, $"The GPU provider refused the job: {ex.Message}", cancellationToken);
        }

        item.StartGenerating();
        db.GenerationRuns.Add(run);
        db.AuditEvents.Add(AuditEvent.Create(now, AuditCategory.Generation, "generation-submitted", "worker", nameof(ContentItem), item.Id, JsonSerializer.Serialize(new
        {
            runId = run.Id,
            recipe = recipe.Name,
            workflow = run.WorkflowName,
            model = run.BaseModelKey,
            loras = run.LoraKeys,
            seed = run.Seed,
            rating = run.TargetRating.ToString(),
            prompt = promptRef?.StorageKey ?? "sql",
        })));
        await db.SaveChangesAsync(cancellationToken);
        return new StartOutcome(StartResult.Submitted, run.JobId);
    }

    public async Task<int> PollAsync(CancellationToken cancellationToken)
    {
        var runs = await db.GenerationRuns
            .Where(r => r.Status == GenerationRunStatus.Submitted && r.JobId != null)
            .OrderBy(r => r.SubmittedAt)
            .ToListAsync(cancellationToken);

        foreach (var run in runs)
        {
            try
            {
                await ProcessAsync(run, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Processing generation run {RunId} failed; will retry.", run.Id);
            }
        }

        return runs.Count;
    }

    /// <summary>Deletes files of rejected and blocked images after 30 days; metadata stays (PRD §7.7).</summary>
    public async Task<int> PurgeRejectedFilesAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow().AddDays(-RejectedFileRetentionDays);
        var images = await db.GeneratedImages
            .Where(i => (i.Decision == ImageDecision.Rejected || i.Decision == ImageDecision.Blocked) && i.FileDeletedAt == null && i.DecisionAt < cutoff)
            .Take(200)
            .ToListAsync(cancellationToken);

        foreach (var image in images)
        {
            await stores.For(image.StoredInNsfwStore ? ContentRating.Nsfw : ContentRating.Sfw).DeleteAsync(image.StorageKey, cancellationToken);
            image.MarkFileDeleted(time.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
        return images.Count;
    }

    private async Task ProcessAsync(GenerationRun run, CancellationToken cancellationToken)
    {
        var result = await gpu.GetResultAsync(run.JobId!, cancellationToken);
        var item = await db.ContentItems.FirstAsync(c => c.Id == run.ContentItemId, cancellationToken);
        var now = time.GetUtcNow();

        switch (result.Status)
        {
            case ImageJobStatus.Queued or ImageJobStatus.Running when now - run.SubmittedAt < JobTimeout:
                return;
            case ImageJobStatus.Queued or ImageJobStatus.Running:
                result = result with { Status = ImageJobStatus.Failed, Error = "Timed out." };
                break;
        }

        if (result.Status == ImageJobStatus.Failed)
        {
            run.Fail(result.Error ?? "Unknown error.", now);
            if (item.State == ContentState.Generating)
            {
                item.GenerationFailed(run.Error!);
            }

            db.AuditEvents.Add(AuditEvent.Create(now, AuditCategory.Generation, "generation-failed", "worker", nameof(ContentItem), item.Id, JsonSerializer.Serialize(new { runId = run.Id, error = run.Error })));
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var rules = await db.VisibilityRules.AsNoTracking().Where(r => r.CharacterId == run.CharacterId).ToListAsync(cancellationToken);
        var faceRules = rules.Where(r => r.IsFaceRule).ToList();
        var ctx = new ImageQcContext(
            run.TargetRating,
            item.TargetPlatform,
            FaceMustBeHidden: faceRules.Any(r => r.Strictness == RuleStrictness.Hard),
            FaceShownAllowed: faceRules.All(r => r.Strictness == RuleStrictness.Soft && run.VisibilityDecisions.GetValueOrDefault(r.Subject)));

        var expectedKeys = ExpectedKeys(run);
        var blocked = 0;
        var recorded = 0;
        foreach (var output in result.Outputs.OrderBy(o => o.Index))
        {
            if (!expectedKeys.Contains(output.StorageKey))
            {
                logger.LogWarning("Run {RunId} reported an unexpected storage key; ignored.", run.Id);
                continue;
            }

            var image = GeneratedImage.Record(run, item.Id, output.Index, output.StorageKey, output.StoredInNsfwStore, now);
            var gate = policy.Images.Inspect(
                image,
                new ImageInspection(output.ClassifiedRating, output.RatingUncertain, output.FaceDetected, output.FaceAgeEstimates, output.Width, output.Height, output.LooksBlank),
                ctx);

            if (gate.MisroutedToSfwStore)
            {
                // NSFW bytes found in Azure: delete at once (ADR-0003).
                await stores.For(ContentRating.Sfw).DeleteAsync(image.StorageKey, cancellationToken);
                image.MarkFileDeleted(now);
            }

            if (gate.ReratedNsfw)
            {
                item.ReRateAsNsfw();
            }

            if (gate.Blocked)
            {
                blocked++;
                db.AuditEvents.Add(AuditEvent.Create(now, AuditCategory.SafetyBlock, "image-blocked", "safety", nameof(GeneratedImage), image.Id, JsonSerializer.Serialize(new { layer = 3, flags = gate.Flags })));
            }

            db.GeneratedImages.Add(image);
            recorded++;
        }

        run.Succeed(now);
        if (item.State == ContentState.Generating)
        {
            item.SubmitForReview();
        }

        db.AuditEvents.Add(AuditEvent.Create(now, AuditCategory.Generation, "generation-completed", "worker", nameof(ContentItem), item.Id, JsonSerializer.Serialize(new { runId = run.Id, images = recorded, blocked })));
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<ImageOutputTarget>> UploadTargetsAsync(GenerationRun run, Guid characterId, CancellationToken cancellationToken)
    {
        var targets = new List<ImageOutputTarget>();
        for (var i = 0; i < run.ImageCount; i++)
        {
            var nsfwKey = StorageKey(characterId, run.Id, i, "nsfw");
            var nsfwUrl = await stores.For(ContentRating.Nsfw).CreateUploadUrlAsync(nsfwKey, UploadUrlLifetime, cancellationToken);
            string? sfwKey = null;
            Uri? sfwUrl = null;
            if (run.TargetRating == ContentRating.Sfw)
            {
                sfwKey = StorageKey(characterId, run.Id, i, "sfw");
                sfwUrl = await stores.For(ContentRating.Sfw).CreateUploadUrlAsync(sfwKey, UploadUrlLifetime, cancellationToken);
            }

            targets.Add(new ImageOutputTarget(i, sfwKey, sfwUrl, nsfwKey, nsfwUrl));
        }

        return targets;
    }

    private static HashSet<string> ExpectedKeys(GenerationRun run)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < run.ImageCount; i++)
        {
            keys.Add(StorageKey(run.CharacterId, run.Id, i, "nsfw"));
            if (run.TargetRating == ContentRating.Sfw)
            {
                keys.Add(StorageKey(run.CharacterId, run.Id, i, "sfw"));
            }
        }

        return keys;
    }

    private static string StorageKey(Guid characterId, Guid runId, int index, string kind) =>
        $"generated/{characterId:N}/{runId:N}/{index:00}-{kind}.png";

    private async Task<Character> LoadCharacterAsync(Guid characterId, CancellationToken cancellationToken) =>
        await db.Characters
            .Include(c => c.AppearanceVersions).ThenInclude(v => v.BodyMarks)
            .Include(c => c.TraitTracks).ThenInclude(t => t.Phases)
            .Include(c => c.VisibilityRules)
            .Include(c => c.Niches)
            .AsSplitQuery()
            .FirstAsync(c => c.Id == characterId, cancellationToken);

    private async Task<List<NicheForPrompt>> LoadNichesAsync(Character character, Recipe recipe, CancellationToken cancellationToken)
    {
        var ids = character.Niches.Select(n => n.NicheId).ToList();
        var niches = await db.Niches.Where(n => ids.Contains(n.Id)).ToListAsync(cancellationToken);
        var result = new List<NicheForPrompt>();
        foreach (var link in character.Niches)
        {
            var niche = niches.FirstOrDefault(n => n.Id == link.NicheId);
            if (niche is null || !niche.IsUsable)
            {
                continue;
            }

            string? vocabulary = null;
            if (niche.SensitiveVocabulary is { } reference && recipe.Explicitness > Explicitness.SfwOnly)
            {
                vocabulary = await sensitive.GetAsync(reference, cancellationToken);
            }

            result.Add(new NicheForPrompt(niche, link.Weight, vocabulary));
        }

        return result;
    }

    /// <summary>Per visibility subject: approved items so far, and how many showed it (PRD §6.7).</summary>
    private async Task<Dictionary<string, (int Posts, int Shown)>> VisibilityHistoryAsync(Guid characterId, CancellationToken cancellationToken)
    {
        var approvedStates = new[] { ContentState.Approved, ContentState.Scheduled, ContentState.Published };
        var decisions = await db.GenerationRuns
            .Where(r => r.CharacterId == characterId && r.Status == GenerationRunStatus.Succeeded)
            .Join(db.ContentItems.Where(c => approvedStates.Contains(c.State) && c.Purpose == ContentPurpose.Publish), r => r.ContentItemId, c => c.Id, (r, _) => r.VisibilityDecisions)
            .ToListAsync(cancellationToken);

        var history = new Dictionary<string, (int Posts, int Shown)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (subject, shown) in decisions.SelectMany(d => d))
        {
            var (posts, count) = history.GetValueOrDefault(subject);
            history[subject] = (posts + 1, count + (shown ? 1 : 0));
        }

        return history;
    }

    private async Task<StartOutcome> NotStartedAsync(ContentItem item, string reason, CancellationToken cancellationToken)
    {
        item.CancelGenerationRequest(reason);
        await db.SaveChangesAsync(cancellationToken);
        return new StartOutcome(StartResult.NotStarted, reason);
    }

    /// <summary>Rejects the item and audits the block with a hash and redacted excerpt only.</summary>
    private async Task<StartOutcome> BlockAsync(ContentItem item, int layer, string prompt, IReadOnlyList<string> codes, string excerpt, CancellationToken cancellationToken)
    {
        var reason = $"Safety layer {layer} blocked the prompt ({string.Join(", ", codes)}).";
        item.BlockAtPrompt(reason);
        db.AuditEvents.Add(AuditEvent.Create(time.GetUtcNow(), AuditCategory.SafetyBlock, "prompt-blocked", "safety", nameof(ContentItem), item.Id, JsonSerializer.Serialize(new
        {
            layer,
            rules = codes,
            sha256 = PromptRedactor.Hash(prompt),
            excerpt,
        })));
        await db.SaveChangesAsync(cancellationToken);
        return new StartOutcome(StartResult.BlockedBySafety, reason);
    }
}
