using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Models;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Domain.Tests;

internal static class Phase2
{
    public static readonly DateTimeOffset Now = new(2027, 3, 15, 18, 0, 0, TimeSpan.Zero);

    public static SensitiveTextRef Ref(string key = "nsfw/x.txt") => SensitiveTextRef.Create(key, new string('a', 64), ContentRating.Nsfw, "test");

    public static Recipe SfwRecipe(int images = 2, params Platform[] platforms) =>
        Recipe.Create("MorningCoffee", ContentType.FeedPost, "{character} with coffee", null, "waist-up", ["casual"], ["home"], images,
            Explicitness.SfwOnly, platforms.Length == 0 ? [Platform.Instagram, Platform.Fanvue] : platforms, "sdxl-character-v1");

    public static GeneratedImage Image(ContentRating rating = ContentRating.Sfw)
    {
        var nsfw = rating == ContentRating.Nsfw;
        var run = GenerationRun.Prepare(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "test", 1, "base", [], "wf", rating, 1,
            nsfw ? null : "prompt", nsfw ? null : "neg", nsfw ? Ref() : null, null, null, new Dictionary<string, bool>(), null, Now);
        return GeneratedImage.Record(run, run.ContentItemId, 0, "generated/x.png", nsfw, Now);
    }
}

public class RecipeTests
{
    [Fact]
    public void Nsfw_recipe_keeps_its_template_out_of_the_database()
    {
        Assert.Throws<DomainRuleException>(() => Recipe.Create("Set", ContentType.PayPerViewPost, "explicit words", null, "", [], [], 4,
            Explicitness.Explicit, [Platform.Fanvue], "wf"));
        var ok = Recipe.Create("Set", ContentType.PayPerViewPost, null, Phase2.Ref(), "", [], [], 4, Explicitness.Explicit, [Platform.Fanvue], "wf");
        Assert.Null(ok.PromptTemplate);
        Assert.Equal(ContentRating.Nsfw, ok.Rating);
    }

    [Fact]
    public void Instagram_recipes_are_sfw_only() =>
        Assert.Throws<DomainRuleException>(() => Recipe.Create("Tease", ContentType.FeedPost, null, Phase2.Ref(), "", [], [], 1,
            Explicitness.Implied, [Platform.Instagram], "wf"));

    [Theory]
    [InlineData("../etc/passwd")]
    [InlineData("a/b")]
    [InlineData("wf.json")]
    [InlineData("")]
    public void Workflow_names_are_plain_identifiers(string workflow) =>
        Assert.Throws<DomainRuleException>(() => Recipe.Create("R", ContentType.FeedPost, "t", null, "", [], [], 1, Explicitness.SfwOnly, [Platform.Fanvue], workflow));

    [Theory]
    [InlineData(0)]
    [InlineData(Recipe.MaxImages + 1)]
    public void Image_count_is_bounded(int count) =>
        Assert.Throws<DomainRuleException>(() => Phase2.SfwRecipe(count));
}

public class GenerationLifecycleTests
{
    private static ContentItem Planned() => ContentItem.Plan(Guid.NewGuid(), Phase2.SfwRecipe(), Platform.Instagram, Phase2.Now);

    [Fact]
    public void Planned_item_goes_through_generation_to_review_and_approval()
    {
        var item = Planned();
        item.RequestGeneration(Phase2.Now, "less smile");
        item.StartGenerating();
        Assert.Equal(ContentState.Generating, item.State);
        Assert.Equal(1, item.GenerationAttempts);
        item.SubmitForReview();
        item.Approve("op", Phase2.Now);
        Assert.Equal(ContentState.Approved, item.State);
    }

    [Fact]
    public void Recipe_must_target_the_platform() =>
        Assert.Throws<DomainRuleException>(() => ContentItem.Plan(Guid.NewGuid(), Phase2.SfwRecipe(1, Platform.Fanvue), Platform.Instagram, Phase2.Now));

    [Fact]
    public void Regenerate_sends_a_reviewed_item_back_with_notes()
    {
        var item = Planned();
        item.RequestGeneration(Phase2.Now);
        item.StartGenerating();
        item.SubmitForReview();
        item.Regenerate(Phase2.Now, "tattoo on the left forearm");
        Assert.Equal(ContentState.Planned, item.State);
        Assert.NotNull(item.GenerationRequestedAt);
        Assert.Equal("tattoo on the left forearm", item.OperatorNotes);
    }

    [Fact]
    public void Reference_sheets_cannot_be_scheduled()
    {
        var sheet = ContentItem.PlanReferenceSheet(Guid.NewGuid(),
            Recipe.Create("ReferenceSheet", ContentType.ReferenceSheet, "{character}, reference sheet", null, "", [], [], 6, Explicitness.SfwOnly, [Platform.Fanvue], "wf"),
            Phase2.Now);
        Assert.Null(sheet.TargetPlatform);
        Assert.Throws<DomainRuleException>(() => sheet.Schedule(Phase2.Now.AddDays(1)));
    }

    [Fact]
    public void Blocked_images_cannot_be_approved_or_unblocked_by_rejection()
    {
        var image = Phase2.Image();
        image.Block("face-age-under-25", Phase2.Now);
        Assert.Throws<DomainRuleException>(() => image.Approve("op", Phase2.Now, []));
        Assert.False(image.IsInLibrary);
    }

    [Fact]
    public void Nsfw_run_needs_a_sensitive_prompt_reference() =>
        Assert.Throws<DomainRuleException>(() => GenerationRun.Prepare(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "t", 1, "b", [], "wf",
            ContentRating.Nsfw, 1, "explicit prompt in plain text", null, null, null, null, new Dictionary<string, bool>(), null, Phase2.Now));
}

public class ReferenceImageTests
{
    [Fact]
    public void Only_approved_engine_images_become_references()
    {
        var image = Phase2.Image();
        Assert.Throws<DomainRuleException>(() => ReferenceImage.FromGenerated(image, "front", Phase2.Now));
        image.Approve("op", Phase2.Now, ["front"]);
        var reference = ReferenceImage.FromGenerated(image, "front", Phase2.Now);
        Assert.Equal(image.CharacterId, reference.CharacterId);
    }

    [Fact]
    public void Synthetic_uploads_need_the_exact_attestation_and_are_treated_as_nsfw()
    {
        Assert.Throws<DomainRuleException>(() => ReferenceImage.FromAttestedSynthetic(Guid.NewGuid(), "k", "l", "op", "yes it's fine", Phase2.Now));
        var reference = ReferenceImage.FromAttestedSynthetic(Guid.NewGuid(), "k", "l", "op", ReferenceImage.RequiredAttestation, Phase2.Now);
        Assert.Equal(ContentRating.Nsfw, reference.Rating);
    }
}

public class CharacterPhase2Tests
{
    [Fact]
    public void Only_approved_niches_can_be_added()
    {
        var character = Character.Create("June", 34, "UTC", PersonaMode.Teasing);
        var niche = Niche.Create("Gym", "fitness", NicheFocus.Aesthetic, [], [], "", Explicitness.SfwOnly, Explicitness.SfwOnly, [Platform.Fanvue]);
        Assert.Throws<DomainRuleException>(() => character.AddNiche(niche, 5));
        niche.MarkApproved(Phase2.Now);
        character.AddNiche(niche, 5);
        Assert.Single(character.Niches);
        Assert.Throws<DomainRuleException>(() => character.AddNiche(niche, 11));
    }

    [Fact]
    public void Trait_bands_describe_the_value_on_a_date()
    {
        var character = Character.Create("June", 34, "UTC", PersonaMode.Teasing);
        var track = character.AddTraitTrack("body fat", "%", 22);
        track.AddPhase("Cut", new DateOnly(2027, 1, 1), 100, 22, 16);
        track.SetPromptBands([new TraitBand(17, "very lean, visible abs"), new TraitBand(21, "toned"), new TraitBand(100, "soft curves")]);
        Assert.Equal("soft curves", track.DescribeOn(new DateOnly(2027, 1, 1)));
        Assert.Equal("very lean, visible abs", track.DescribeOn(new DateOnly(2027, 4, 10)));
    }

    [Fact]
    public void Similar_characters_are_flagged()
    {
        var dims = ArchetypeDimension.Create("Aesthetic", "", ["sporty", "goth"]);
        var a = Character.Create("A", 30, "UTC", PersonaMode.Supportive);
        var b = Character.Create("B", 31, "UTC", PersonaMode.Supportive);
        var c = Character.Create("C", 44, "UTC", PersonaMode.Domme);
        a.SetDimension(dims, "sporty");
        b.SetDimension(dims, "sporty");
        c.SetDimension(dims, "goth");

        var results = CharacterSimilarity.CompareWithAll(a, [b, c]);
        Assert.Equal("B", results[0].OtherName);
        Assert.True(results[0].Overlap >= CharacterSimilarity.WarningThreshold);
        Assert.True(results.Single(r => r.OtherName == "C").Overlap < CharacterSimilarity.WarningThreshold);
    }
}

public class ModelLicenceTests
{
    private static readonly ModelAsset[] Registry =
    [
        ModelAsset.Register("sdxl-base-1.0", ModelKind.BaseModel, ModelStyle.Photoreal, "OpenRAIL++", null, true, null, "", Phase2.Now),
        ModelAsset.Register("nc-model", ModelKind.BaseModel, ModelStyle.Photoreal, "NC", null, false, null, "", Phase2.Now),
        ModelAsset.Register("june-v1", ModelKind.Lora, null, "own", null, true, null, "", Phase2.Now),
    ];

    [Fact]
    public void Registered_commercial_models_pass() => Assert.Empty(ModelLicencePolicy.Check("sdxl-base-1.0", ["june-v1"], Registry));

    [Theory]
    [InlineData("nc-model", "june-v1")]
    [InlineData("unknown", "june-v1")]
    [InlineData("sdxl-base-1.0", "unregistered-lora")]
    [InlineData("june-v1", "june-v1")]
    public void Unregistered_noncommercial_or_wrong_kind_models_are_refused(string baseModel, string lora) =>
        Assert.NotEmpty(ModelLicencePolicy.Check(baseModel, [lora], Registry));

    [Fact]
    public void A_base_model_is_required() => Assert.NotEmpty(ModelLicencePolicy.Check(null, [], Registry));
}
