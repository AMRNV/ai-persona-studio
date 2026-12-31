using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Safety.Content;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Infrastructure.Generation;

/// <summary>Per-image decision from the approval queue.</summary>
public sealed record ImageReview(Guid ImageId, bool Approve, IReadOnlyList<string> Tags);

/// <summary>
/// Operator actions on content (PRD §7.6, §16.3): planning, sending to generation, approving, rejecting,
/// regenerating, turning approved images into references, and saving niches and recipes whose explicit
/// text goes to S3. Every decision is audited (PRD §9.3).
/// </summary>
public sealed class ContentStudio(
    PersonaStudioDbContext db,
    WellbeingPolicyEngine policy,
    IMediaStoreRouter stores,
    ISensitiveTextStore sensitive,
    TimeProvider time,
    IGenerationWakeup wakeup)
{
    public static readonly TimeSpan ReadUrlLifetime = TimeSpan.FromMinutes(15);

    public async Task<ContentItem> PlanAsync(Guid characterId, Guid recipeId, Platform platform, DateTimeOffset plannedFor, decimal? priceCad, bool generateNow, string by, CancellationToken cancellationToken)
    {
        var recipe = await db.Recipes.FirstAsync(r => r.Id == recipeId, cancellationToken);
        var item = ContentItem.Plan(characterId, recipe, platform, plannedFor, priceCad);
        if (generateNow)
        {
            item.RequestGeneration(time.GetUtcNow());
        }

        db.ContentItems.Add(item);
        Audit(AuditCategory.Generation, "content-planned", by, item.Id, new { recipe = recipe.Name, platform = platform.ToString() });
        await db.SaveChangesAsync(cancellationToken);
        if (generateNow)
        {
            await wakeup.SignalAsync(cancellationToken);
        }

        return item;
    }

    /// <summary>Plans and requests a reference sheet for a character (PRD §6.12).</summary>
    public async Task<ContentItem> PlanReferenceSheetAsync(Guid characterId, string by, CancellationToken cancellationToken)
    {
        var recipe = await db.Recipes.FirstOrDefaultAsync(r => r.ContentType == ContentType.ReferenceSheet && r.IsActive, cancellationToken)
                     ?? throw new DomainRuleException("No active reference-sheet recipe exists.");
        var item = ContentItem.PlanReferenceSheet(characterId, recipe, time.GetUtcNow());
        item.RequestGeneration(time.GetUtcNow());
        db.ContentItems.Add(item);
        Audit(AuditCategory.Generation, "reference-sheet-planned", by, item.Id, null);
        await db.SaveChangesAsync(cancellationToken);
        await wakeup.SignalAsync(cancellationToken);
        return item;
    }

    public async Task RequestGenerationAsync(Guid itemId, string? notes, string by, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == itemId, cancellationToken);
        item.RequestGeneration(time.GetUtcNow(), notes);
        Audit(AuditCategory.Generation, "generation-requested", by, item.Id, null);
        await db.SaveChangesAsync(cancellationToken);
        await wakeup.SignalAsync(cancellationToken);
    }

    /// <summary>
    /// Applies per-image decisions. The item is approved when at least one image is approved and none are
    /// left pending; rejected when every image is rejected or blocked.
    /// </summary>
    public async Task ReviewAsync(Guid itemId, IReadOnlyList<ImageReview> reviews, string by, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == itemId, cancellationToken);
        var images = await db.GeneratedImages.Where(i => i.ContentItemId == itemId).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();

        foreach (var review in reviews)
        {
            var image = images.First(i => i.Id == review.ImageId);
            if (review.Approve)
            {
                image.Approve(by, now, review.Tags);
            }
            else
            {
                image.Reject(by, now, review.Tags);
            }

            Audit(AuditCategory.Approval, review.Approve ? "image-approved" : "image-rejected", by, image.Id, new { tags = review.Tags });
        }

        if (item.State == ContentState.InReview && images.All(i => i.Decision != ImageDecision.Pending))
        {
            if (images.Any(i => i.Decision == ImageDecision.Approved))
            {
                item.Approve(by, now);
                Audit(AuditCategory.Approval, "content-approved", by, item.Id, null);
            }
            else
            {
                item.Reject("Every image was rejected or blocked.");
                Audit(AuditCategory.Approval, "content-rejected", by, item.Id, null);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RejectAsync(Guid itemId, IReadOnlyList<string> tags, string by, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == itemId, cancellationToken);
        var now = time.GetUtcNow();
        foreach (var image in await db.GeneratedImages.Where(i => i.ContentItemId == itemId && (i.Decision == ImageDecision.Pending || (i.Decision == ImageDecision.Blocked && i.DecisionBy == "safety"))).ToListAsync(cancellationToken))
        {
            image.Reject(by, now, tags);
        }

        item.Reject(tags.Count == 0 ? "Rejected by operator." : string.Join(", ", tags));
        Audit(AuditCategory.Approval, "content-rejected", by, item.Id, new { tags });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Rejects the pending images and sends the item back to generation with notes.</summary>
    public async Task RegenerateAsync(Guid itemId, string? notes, IReadOnlyList<string> tags, string by, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == itemId, cancellationToken);
        var now = time.GetUtcNow();
        foreach (var image in await db.GeneratedImages.Where(i => i.ContentItemId == itemId && i.Decision == ImageDecision.Pending).ToListAsync(cancellationToken))
        {
            image.Reject(by, now, [.. tags, "regenerated"]);
        }

        if (notes is not null && !policy.CheckPrompt(notes).IsAllowed)
        {
            throw new DomainRuleException("The notes use a prohibited term.");
        }

        item.Regenerate(now, notes);
        Audit(AuditCategory.Approval, "content-regenerate", by, item.Id, new { tags });
        await db.SaveChangesAsync(cancellationToken);
        await wakeup.SignalAsync(cancellationToken);
    }

    public async Task<ReferenceImage> UseAsReferenceAsync(Guid imageId, string label, string by, CancellationToken cancellationToken)
    {
        var image = await db.GeneratedImages.FirstAsync(i => i.Id == imageId, cancellationToken);
        var reference = ReferenceImage.FromGenerated(image, label, time.GetUtcNow());
        db.ReferenceImages.Add(reference);
        Audit(AuditCategory.Approval, "reference-added", by, reference.Id, new { label, source = reference.Source.ToString() });
        await db.SaveChangesAsync(cancellationToken);
        return reference;
    }

    /// <summary>Saves a caption draft. NSFW captions go to S3; captions pass safety layer 1.</summary>
    public async Task SetCaptionAsync(Guid itemId, string? caption, string by, CancellationToken cancellationToken)
    {
        var item = await db.ContentItems.FirstAsync(c => c.Id == itemId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(caption) && policy.CheckPrompt(caption) is { IsAllowed: false } check)
        {
            throw new DomainRuleException($"The caption uses a prohibited term ({string.Join(", ", check.Matches.Select(m => m.Category).Distinct())}).");
        }

        var old = item.CaptionRef;
        if (item.Rating == ContentRating.Nsfw)
        {
            var reference = string.IsNullOrWhiteSpace(caption) ? null : await sensitive.PutAsync(caption, ContentRating.Nsfw, $"{item.RecipeName} caption", cancellationToken);
            item.SetCaption(null, reference);
        }
        else
        {
            item.SetCaption(caption, null);
        }

        Audit(AuditCategory.Approval, "caption-saved", by, item.Id, null);
        await db.SaveChangesAsync(cancellationToken);
        if (old is not null)
        {
            await sensitive.DeleteAsync(old, cancellationToken);
        }
    }

    public async Task<string?> GetCaptionAsync(ContentItem item, CancellationToken cancellationToken) =>
        item.CaptionRef is { } reference ? await TryGetSensitiveAsync(reference, cancellationToken) : item.Caption;

    /// <summary>Short-lived URL the browser loads the image from directly (SFW from Blob, NSFW from S3).</summary>
    public Task<Uri> ReadUrlAsync(GeneratedImage image, CancellationToken cancellationToken) =>
        stores.For(image.StoredInNsfwStore ? ContentRating.Nsfw : ContentRating.Sfw).CreateReadUrlAsync(image.StorageKey, ReadUrlLifetime, cancellationToken);

    public Task<Uri> ReadUrlAsync(ReferenceImage reference, CancellationToken cancellationToken) =>
        stores.For(reference.Rating).CreateReadUrlAsync(reference.StorageKey, ReadUrlLifetime, cancellationToken);

    /// <summary>
    /// Creates or updates a niche. Explicit vocabulary goes to S3. The niche returns to Draft and is
    /// reviewed by the safety gate straight away.
    /// </summary>
    public async Task<(Niche Niche, NicheReview Review)> SaveNicheAsync(Guid? nicheId, NicheInput input, string by, CancellationToken cancellationToken)
    {
        var vocabularyRef = string.IsNullOrWhiteSpace(input.SensitiveVocabulary)
            ? null
            : await sensitive.PutAsync(input.SensitiveVocabulary.Trim(), ContentRating.Nsfw, $"{input.Name} vocabulary", cancellationToken);

        Niche niche;
        Domain.Storage.SensitiveTextRef? old = null;
        if (nicheId is { } id)
        {
            niche = await db.Niches.FirstAsync(n => n.Id == id, cancellationToken);
            old = niche.SensitiveVocabulary;
            niche.Update(input.Name, input.Description, input.Focus, input.VisualVocabulary, input.NegativeVocabulary, input.ChatToneNotes, input.MinExplicitness, input.MaxExplicitness, input.Platforms, vocabularyRef);
        }
        else
        {
            niche = Niche.Create(input.Name, input.Description, input.Focus, input.VisualVocabulary, input.NegativeVocabulary, input.ChatToneNotes, input.MinExplicitness, input.MaxExplicitness, input.Platforms, vocabularyRef);
            db.Niches.Add(niche);
        }

        var review = policy.Niches.Review(niche, input.SensitiveVocabulary?.Trim());
        Audit(review.Approved ? AuditCategory.Approval : AuditCategory.SafetyBlock, review.Approved ? "niche-approved" : "niche-rejected", by, niche.Id, new { reasons = review.Reasons });
        await db.SaveChangesAsync(cancellationToken);

        if (old is not null)
        {
            await sensitive.DeleteAsync(old, cancellationToken);
        }

        return (niche, review);
    }

    /// <summary>Creates a recipe; implied/explicit templates go to S3. SFW templates pass safety layer 1.</summary>
    public async Task<Recipe> CreateRecipeAsync(RecipeInput input, string by, CancellationToken cancellationToken)
    {
        var check = policy.CheckPrompt(input.Template);
        if (!check.IsAllowed)
        {
            throw new DomainRuleException($"The template uses a prohibited term ({string.Join(", ", check.Matches.Select(m => m.Category).Distinct())}).");
        }

        var nsfw = input.Explicitness.ToRating() == ContentRating.Nsfw;
        var templateRef = nsfw ? await sensitive.PutAsync(input.Template.Trim(), ContentRating.Nsfw, $"{input.Name} template", cancellationToken) : null;
        try
        {
            var recipe = Recipe.Create(input.Name, input.ContentType, nsfw ? null : input.Template, templateRef, input.Framing, input.OutfitTags, input.LocationTags, input.ImageCount, input.Explicitness, input.Platforms, input.WorkflowName);
            db.Recipes.Add(recipe);
            Audit(AuditCategory.Operations, "recipe-created", by, recipe.Id, new { recipe.Name });
            await db.SaveChangesAsync(cancellationToken);
            return recipe;
        }
        catch
        {
            if (templateRef is not null)
            {
                await sensitive.DeleteAsync(templateRef, cancellationToken);
            }

            throw;
        }
    }

    public async Task<string?> TryGetSensitiveAsync(Domain.Storage.SensitiveTextRef reference, CancellationToken cancellationToken)
    {
        try
        {
            return await sensitive.GetAsync(reference, cancellationToken);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or Amazon.S3.AmazonS3Exception)
        {
            return null;
        }
    }

    private void Audit(AuditCategory category, string action, string by, Guid subjectId, object? details) =>
        db.AuditEvents.Add(AuditEvent.Create(time.GetUtcNow(), category, action, by, "subject", subjectId, details is null ? null : JsonSerializer.Serialize(details)));
}

public sealed record NicheInput(
    string Name,
    string Description,
    NicheFocus Focus,
    IReadOnlyList<string> VisualVocabulary,
    IReadOnlyList<string> NegativeVocabulary,
    string ChatToneNotes,
    Explicitness MinExplicitness,
    Explicitness MaxExplicitness,
    IReadOnlyList<Platform> Platforms,
    string? SensitiveVocabulary);

public sealed record RecipeInput(
    string Name,
    ContentType ContentType,
    string Template,
    string Framing,
    IReadOnlyList<string> OutfitTags,
    IReadOnlyList<string> LocationTags,
    int ImageCount,
    Explicitness Explicitness,
    IReadOnlyList<Platform> Platforms,
    string WorkflowName);
