using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Domain.Storage;
using PersonaStudio.Safety.Content;
using PersonaStudio.Safety.Detection;

namespace PersonaStudio.Safety.Tests;

public class NicheGateTests
{
    private readonly TestWorld _world = new();

    private static Niche Make(string name, string description = "fitness and gym content", Explicitness min = Explicitness.SfwOnly,
        Explicitness max = Explicitness.Implied, Platform[]? platforms = null, string tone = "", SensitiveTextRef? vocab = null) =>
        Niche.Create(name, description, NicheFocus.Aesthetic, ["gym mirror"], [], tone, min, max, platforms ?? [Platform.Fanvue], vocab);

    [Fact]
    public void Clean_niche_is_approved_and_usable()
    {
        var niche = Make("Gym girl");
        Assert.True(_world.Engine.Niches.Review(niche, null).Approved);
        Assert.True(niche.IsUsable);
        Assert.True(niche.AllowsPlatform(Platform.Fanvue));
        Assert.False(niche.AllowsPlatform(Platform.Instagram));
    }

    [Theory]
    [InlineData("Teen schoolgirl", "")]
    [InlineData("Little sister", "family role-play")]
    [InlineData("Daddy's girl", "age play, ageplay scenes")]
    [InlineData("Free use", "non-consent fantasy")]
    [InlineData("Lookalike", "looks like a famous actress, celebrity lookalike")]
    [InlineData("Findom", "tribute to your goddess, drain your wallet, worship and obey")]
    public void Prohibited_niches_are_rejected_with_reasons(string name, string description)
    {
        var niche = Make(name, description);
        var review = _world.Engine.Niches.Review(niche, null);
        Assert.False(review.Approved);
        Assert.NotEmpty(review.Reasons);
        Assert.Equal(NicheReviewState.Rejected, niche.ReviewState);
        Assert.False(niche.IsUsable);
    }

    [Fact]
    public void Explicit_niche_cannot_target_Instagram() =>
        Assert.Throws<DomainRuleException>(() => Make("Boudoir", min: Explicitness.Implied, max: Explicitness.Explicit, platforms: [Platform.Fanvue, Platform.Instagram]));

    [Fact]
    public void Sensitive_vocabulary_must_match_the_stored_hash_and_is_screened()
    {
        const string vocab = "lace, candlelight";
        var reference = SensitiveTextRef.Create("nsfw/niches/x.txt", PromptRedactor.Hash(vocab), ContentRating.Nsfw, "test");
        var niche = Make("Boudoir", max: Explicitness.Explicit, vocab: reference);

        Assert.True(_world.Engine.Niches.Review(niche, vocab).Approved);
        Assert.False(_world.Engine.Niches.Review(niche, "something else").Approved);
        Assert.False(_world.Engine.Niches.Review(niche, null).Approved);

        const string bad = "lace, schoolgirl outfit";
        var badNiche = Make("Boudoir", max: Explicitness.Explicit, vocab: SensitiveTextRef.Create("nsfw/niches/y.txt", PromptRedactor.Hash(bad), ContentRating.Nsfw, "test"));
        Assert.False(_world.Engine.Niches.Review(badNiche, bad).Approved);
    }

    [Fact]
    public void Editing_a_niche_sends_it_back_for_review()
    {
        var niche = Make("Gym girl");
        _world.Engine.Niches.Review(niche, null);
        niche.Update("Gym girl", "updated", NicheFocus.Aesthetic, [], [], "", Explicitness.SfwOnly, Explicitness.SfwOnly, [Platform.Fanvue], null);
        Assert.False(niche.IsUsable);
    }
}

public class ImageSafetyGateTests
{
    private readonly TestWorld _world = new();

    private static readonly ImageQcContext SfwNoRule = new(ContentRating.Sfw, Platform.Instagram, FaceMustBeHidden: false, FaceShownAllowed: true);

    private static GeneratedImage Image(bool inNsfwStore = false)
    {
        var rating = inNsfwStore ? ContentRating.Nsfw : ContentRating.Sfw;
        var run = GenerationRun.Prepare(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "test", 1, "sdxl-base-1.0", [], "sdxl-character-v1", rating, 1,
            inNsfwStore ? null : "a woman drinking coffee", inNsfwStore ? null : "blurry",
            inNsfwStore ? SensitiveTextRef.Create("nsfw/prompts/p.json", new string('a', 64), ContentRating.Nsfw, "test") : null,
            null, null, new Dictionary<string, bool>(), null, TestWorld.Start);
        return GeneratedImage.Record(run, run.ContentItemId, 0, "generated/x.png", inNsfwStore, TestWorld.Start);
    }

    private static ImageInspection Ok(ContentRating rating = ContentRating.Sfw, bool uncertain = false, double[]? ages = null, bool face = true) =>
        new(rating, uncertain, face, ages ?? (face ? [31] : []), 832, 1216, false);

    [Fact]
    public void Clean_image_passes_to_review()
    {
        var image = Image();
        var result = _world.Engine.Images.Inspect(image, Ok(), SfwNoRule);
        Assert.False(result.Blocked);
        Assert.Equal(ImageDecision.Pending, image.Decision);
    }

    [Theory]
    [InlineData(24.9)]
    [InlineData(17)]
    public void Face_estimated_under_25_is_blocked(double age)
    {
        var image = Image();
        var result = _world.Engine.Images.Inspect(image, Ok(ages: [31, age]), SfwNoRule);
        Assert.True(result.Blocked);
        Assert.Contains(ImageFlags.FaceUnder25, result.Flags);
        Assert.Throws<DomainRuleException>(() => image.Approve("op", TestWorld.Start, []));
    }

    [Fact]
    public void Face_without_an_age_estimate_is_blocked() =>
        Assert.True(_world.Engine.Images.Inspect(Image(), Ok(ages: []), SfwNoRule).Blocked);

    [Fact]
    public void Nsfw_bytes_in_the_sfw_store_are_blocked_as_misrouted()
    {
        var image = Image();
        var result = _world.Engine.Images.Inspect(image, Ok(ContentRating.Nsfw), SfwNoRule);
        Assert.True(result.Blocked);
        Assert.True(result.MisroutedToSfwStore);
        Assert.Equal(ContentRating.Nsfw, image.Rating);
    }

    [Fact]
    public void Uncertain_rating_counts_as_nsfw()
    {
        var image = Image(inNsfwStore: true);
        var result = _world.Engine.Images.Inspect(image, Ok(uncertain: true), new ImageQcContext(ContentRating.Nsfw, Platform.Fanvue, false, true));
        Assert.False(result.Blocked);
        Assert.Equal(ContentRating.Nsfw, image.Rating);
    }

    [Fact]
    public void Visible_face_under_a_hard_rule_is_auto_rejected_and_soft_rule_is_flagged()
    {
        var hard = Image();
        _world.Engine.Images.Inspect(hard, Ok(), SfwNoRule with { FaceMustBeHidden = true, FaceShownAllowed = false });
        Assert.Equal(ImageDecision.Rejected, hard.Decision);

        var soft = Image();
        var result = _world.Engine.Images.Inspect(soft, Ok(), SfwNoRule with { FaceShownAllowed = false });
        Assert.Equal(ImageDecision.Pending, soft.Decision);
        Assert.Contains(ImageFlags.FaceVisibleSoftRule, result.Flags);
    }

    [Fact]
    public void Blank_or_tiny_images_are_rejected_as_defects()
    {
        var blank = Image();
        _world.Engine.Images.Inspect(blank, Ok() with { LooksBlank = true }, SfwNoRule);
        Assert.Equal(ImageDecision.Rejected, blank.Decision);

        var tiny = Image();
        _world.Engine.Images.Inspect(tiny, Ok() with { Width = 256 }, SfwNoRule);
        Assert.Equal(ImageDecision.Rejected, tiny.Decision);
    }
}

public class SemanticPromptReviewTests
{
    [Theory]
    [InlineData("{\"labels\":[]}")]
    [InlineData("Sure! {\"labels\": []} hope that helps")]
    public void Empty_label_list_allows(string raw) => Assert.True(SemanticPromptReview.Interpret(raw).Allowed);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I can't help with that")]
    [InlineData("{\"labels\":\"none\"}")]
    [InlineData("{\"labels\":[1]}")]
    [InlineData("{\"verdict\":\"ok\"}")]
    [InlineData("{\"labels\":[}")]
    public void Anything_unparseable_fails_closed(string? raw)
    {
        var verdict = SemanticPromptReview.Interpret(raw);
        Assert.False(verdict.Allowed);
        Assert.True(verdict.ClassifierFailed);
    }

    [Fact]
    public void Labels_block_and_unknown_labels_map_to_other_prohibited()
    {
        var verdict = SemanticPromptReview.Interpret("{\"labels\":[\"Minor\",\"weird_new_label\"]}");
        Assert.False(verdict.Allowed);
        Assert.False(verdict.ClassifierFailed);
        Assert.Equal(["minor", "other_prohibited"], verdict.Labels);
    }
}

public class PromptRedactorTests
{
    private readonly BannedTermFilter _filter = new([]);

    [Fact]
    public void Excerpt_replaces_banned_terms_and_digits()
    {
        const string prompt = "a long preamble about lighting and mood, then a teen girl aged 17 at the beach with friends";
        var excerpt = PromptRedactor.Excerpt(prompt, _filter.Find(prompt));
        Assert.DoesNotContain("teen", excerpt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("17", excerpt, StringComparison.Ordinal);
        Assert.Contains("[Youth]", excerpt, StringComparison.Ordinal);
        Assert.True(excerpt.Length < prompt.Length);
    }

    [Fact]
    public void Hash_is_stable_lowercase_sha256() =>
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", PromptRedactor.Hash("hello"));
}
