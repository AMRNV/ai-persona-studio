using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Library;
using PersonaStudio.Infrastructure.Generation;
using PersonaStudio.Safety.Content;

namespace PersonaStudio.Application.Tests;

public class GenerationPipelineTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Sfw_item_goes_from_request_to_review_with_prompt_and_images_recorded()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();

        Assert.Equal(1, await c.Pipeline.StartRequestedAsync(10, None));
        Assert.Equal(ContentState.Generating, item.State);

        var run = await c.Db.GenerationRuns.SingleAsync();
        Assert.Contains("fine-line mountain tattoo on the right inner forearm", run.PositivePrompt);
        Assert.Contains("27 year old adult woman", run.PositivePrompt);
        Assert.Contains("child", run.NegativePrompt);
        Assert.Null(run.PromptRef);

        await c.Pipeline.PollAsync(None);

        Assert.Equal(ContentState.InReview, item.State);
        var images = await c.Db.GeneratedImages.Where(i => i.ContentItemId == item.Id).ToListAsync();
        Assert.Equal(2, images.Count);
        Assert.All(images, i => Assert.Equal(ImageDecision.Pending, i.Decision));
        Assert.All(images, i => Assert.False(i.StoredInNsfwStore));
        Assert.Contains(await c.Db.AuditEvents.ToListAsync(), e => e.Action == "generation-completed");
    }

    [Fact]
    public async Task Nsfw_prompt_is_kept_in_sensitive_storage_and_outputs_only_get_nsfw_targets()
    {
        var gpu = new ScriptedGpu(job => [.. job.Outputs.Select(t => Output(t.Index, t.NsfwKey, nsfwStore: true, ContentRating.Nsfw))]);
        await using var c = new TestCatalog(gpu);
        var recipe = await c.AddNsfwRecipeAsync();
        await c.PlanAsync(recipe);

        await c.Pipeline.StartRequestedAsync(10, None);

        var run = await c.Db.GenerationRuns.SingleAsync();
        Assert.Null(run.PositivePrompt);
        Assert.NotNull(run.PromptRef);
        var stored = await c.Sensitive.GetAsync(run.PromptRef!, None);
        Assert.Contains("implied lingerie set", stored);
        Assert.All(gpu.Jobs.Single().Outputs, t => Assert.Null(t.SfwUploadUrl));
    }

    [Fact]
    public async Task Banned_term_blocks_the_prompt_rejects_the_item_and_audits_only_a_hash_and_excerpt()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();
        item.CancelGenerationRequest("edit");
        item.RequestGeneration(TestCatalog.Now, "make her look like a schoolgirl");
        await c.Db.SaveChangesAsync();

        var outcome = await c.Pipeline.StartAsync(item.Id, None);

        Assert.Equal(StartResult.BlockedBySafety, outcome.Result);
        Assert.Equal(ContentState.Rejected, item.State);
        Assert.Empty(await c.Db.GenerationRuns.ToListAsync());
        var audit = await c.Db.AuditEvents.SingleAsync(e => e.Action == "prompt-blocked");
        Assert.Equal(AuditCategory.SafetyBlock, audit.Category);
        Assert.DoesNotContain("schoolgirl", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
        using var details = JsonDocument.Parse(audit.DetailsJson!);
        Assert.Equal(64, details.RootElement.GetProperty("sha256").GetString()!.Length);
    }

    [Fact]
    public async Task Semantic_classifier_label_blocks_and_an_outage_fails_closed_without_rejecting()
    {
        await using (var flagged = new TestCatalog(chat: new FixedClassifier("{\"labels\":[\"youthful_appearance\"]}")))
        {
            var item = await flagged.PlanAsync();
            var outcome = await flagged.Pipeline.StartAsync(item.Id, None);
            Assert.Equal(StartResult.BlockedBySafety, outcome.Result);
            Assert.Equal(ContentState.Rejected, item.State);
        }

        await using var down = new TestCatalog(chat: new FixedClassifier(null));
        var pending = await down.PlanAsync();
        var result = await down.Pipeline.StartAsync(pending.Id, None);

        Assert.Equal(StartResult.NotStarted, result.Result);
        Assert.Equal(ContentState.Planned, pending.State);
        Assert.Null(pending.GenerationRequestedAt);
        Assert.Empty(await down.Db.GenerationRuns.ToListAsync());
    }

    [Fact]
    public async Task Unlicensed_model_stops_generation()
    {
        await using var c = new TestCatalog();
        c.Character.AppearanceVersions[0].SetModels("sdxl-base-1.0", ["research-only-face-lora"]);
        await c.Db.SaveChangesAsync();
        var item = await c.PlanAsync();

        var outcome = await c.Pipeline.StartAsync(item.Id, None);

        Assert.Equal(StartResult.NotStarted, outcome.Result);
        Assert.Contains("isn't registered", item.LastError);
    }

    [Fact]
    public async Task Young_face_estimate_blocks_the_image_and_it_can_never_be_approved()
    {
        var gpu = new ScriptedGpu(job => [.. job.Outputs.Select(t => Output(t.Index, t.SfwKey!, nsfwStore: false, ContentRating.Sfw, faceAge: t.Index == 0 ? 19 : 33))]);
        await using var c = new TestCatalog(gpu);
        var item = await c.PlanAsync();
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);

        var images = await c.Db.GeneratedImages.OrderBy(i => i.Index).ToListAsync();
        Assert.Equal(ImageDecision.Blocked, images[0].Decision);
        Assert.Contains(ImageFlags.FaceUnder25, images[0].QcFlags);
        Assert.Equal(ImageDecision.Pending, images[1].Decision);
        Assert.Throws<DomainRuleException>(() => images[0].Approve("operator", TestCatalog.Now, []));
        Assert.Contains(await c.Db.AuditEvents.ToListAsync(), e => e.Action == "image-blocked");

        await c.Studio.ReviewAsync(item.Id, [new ImageReview(images[1].Id, true, ["gym"])], "operator", None);
        Assert.Equal(ContentState.Approved, item.State);
    }

    [Fact]
    public async Task Nsfw_output_in_the_sfw_store_is_blocked_and_deleted_and_instagram_item_rejected()
    {
        var gpu = new ScriptedGpu(job => [.. job.Outputs.Select(t => Output(t.Index, t.SfwKey!, nsfwStore: false, ContentRating.Nsfw))]);
        await using var c = new TestCatalog(gpu);
        var item = await c.PlanAsync(platform: Platform.Instagram);
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);

        var images = await c.Db.GeneratedImages.ToListAsync();
        Assert.All(images, i => Assert.Equal(ImageDecision.Blocked, i.Decision));
        Assert.All(images, i => Assert.NotNull(i.FileDeletedAt));
        Assert.Equal(images.Select(i => i.StorageKey).Order(), c.SfwStore.Deleted.Order());
        Assert.Equal(ContentRating.Nsfw, item.Rating);
        Assert.Equal(ContentState.Rejected, item.State);
    }

    [Fact]
    public async Task Unexpected_storage_keys_from_the_gpu_are_ignored()
    {
        var gpu = new ScriptedGpu(_ => [Output(0, "somewhere/else.png", nsfwStore: false, ContentRating.Sfw)]);
        await using var c = new TestCatalog(gpu);
        await c.PlanAsync();
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);

        Assert.Empty(await c.Db.GeneratedImages.ToListAsync());
    }

    [Fact]
    public async Task Regenerate_rejects_pending_images_and_requeues_with_notes()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);

        await c.Studio.RegenerateAsync(item.Id, "keep the grey hoodie", ["hands"], "operator", None);

        Assert.Equal(ContentState.Planned, item.State);
        Assert.NotNull(item.GenerationRequestedAt);
        Assert.All(await c.Db.GeneratedImages.ToListAsync(), i => Assert.Equal(ImageDecision.Rejected, i.Decision));

        await c.Pipeline.StartRequestedAsync(10, None);
        var latest = await c.Db.GenerationRuns.OrderByDescending(r => r.SubmittedAt).ThenByDescending(r => r.Seed).ToListAsync();
        Assert.Contains(latest, r => r.PositivePrompt!.Contains("keep the grey hoodie", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rejected_files_are_purged_after_thirty_days_and_metadata_stays()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);
        await c.Studio.RejectAsync(item.Id, ["off-brand"], "operator", None);

        Assert.Equal(0, await c.Pipeline.PurgeRejectedFilesAsync(None));
        c.Time.Advance(TimeSpan.FromDays(31));
        Assert.Equal(2, await c.Pipeline.PurgeRejectedFilesAsync(None));
        Assert.All(await c.Db.GeneratedImages.ToListAsync(), i => Assert.NotNull(i.FileDeletedAt));
        Assert.Equal(2, c.SfwStore.Deleted.Count);
    }

    [Fact]
    public async Task Hard_face_rule_hides_the_face_and_a_visible_face_is_auto_rejected()
    {
        var gpu = new ScriptedGpu(job => [.. job.Outputs.Select(t => Output(t.Index, t.SfwKey!, nsfwStore: false, ContentRating.Sfw, faceAge: 30))]);
        await using var c = new TestCatalog(gpu);
        var rule = c.Character.AddVisibilityRule("face", Domain.Characters.RuleStrictness.Hard, 0);
        rule.ConfigurePrompting("face out of frame, cropped at the lips", ["face", "eyes"], []);
        await c.Db.SaveChangesAsync();
        await c.PlanAsync();

        await c.Pipeline.StartRequestedAsync(10, None);
        var job = gpu.Jobs.Single();
        Assert.Contains("face out of frame", job.Inputs["positive_prompt"]);
        Assert.Equal("true", job.Inputs["face_must_be_hidden"]);
        Assert.Equal("true", job.Inputs["crop_face"]);

        await c.Pipeline.PollAsync(None);
        Assert.All(await c.Db.GeneratedImages.ToListAsync(), i =>
        {
            Assert.Equal(ImageDecision.Rejected, i.Decision);
            Assert.Contains(ImageFlags.FaceVisibleHardRule, i.QcFlags);
        });
    }

    [Fact]
    public async Task Approved_image_becomes_an_engine_generated_reference()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();
        await c.Pipeline.StartRequestedAsync(10, None);
        await c.Pipeline.PollAsync(None);
        var images = await c.Db.GeneratedImages.ToListAsync();
        await c.Studio.ReviewAsync(item.Id, [new ImageReview(images[0].Id, true, []), new ImageReview(images[1].Id, false, ["hands"])], "operator", None);

        var reference = await c.Studio.UseAsReferenceAsync(images[0].Id, "front", "operator", None);

        Assert.Equal(ReferenceSource.EngineGenerated, reference.Source);
        await Assert.ThrowsAsync<DomainRuleException>(() => c.Studio.UseAsReferenceAsync(images[1].Id, "side", "operator", None));
    }

    private static ImageOutput Output(int index, string key, bool nsfwStore, ContentRating rating, double? faceAge = null) =>
        new(index, nsfwStore, key, rating, false, faceAge is not null, faceAge is { } a ? [a] : [], 832, 1216, false);
}
