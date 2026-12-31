using PersonaStudio.Application.Characters;
using PersonaStudio.Application.Generation;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Infrastructure.Providers;
using PersonaStudio.Safety.Policy;
using Xunit;

namespace PersonaStudio.Application.Tests;

public sealed class PromptBuilderTests
{
    private static readonly DateOnly Day = new(2027, 3, 15);

    private static Character June(int age = 22)
    {
        var june = Character.Create("June", age, "UTC", PersonaMode.Teasing);
        var look = june.AddAppearanceVersion(new DateOnly(2027, 1, 1), "auburn hair, freckles");
        look.SetFixedTraits(["green eyes"]);
        look.SetModels("sdxl-base-1.0", ["june-v1"]);
        look.AddBodyMark(BodyMarkType.Tattoo, "inner forearm", BodySide.Left, "fine-line mountain tattoo");
        return june;
    }

    private static Recipe Recipe(Explicitness explicitness = Explicitness.SfwOnly) =>
        Domain.Content.Recipe.Create("Coffee", ContentType.FeedPost, "{character} with coffee", null, "waist-up", [], [], 1, explicitness, [Platform.Fanvue], "wf");

    private static PromptSpec Build(Character character, Recipe? recipe = null, Dictionary<Guid, bool>? shown = null, IReadOnlyList<NicheForPrompt>? niches = null) =>
        PromptBuilder.Build(new PromptInputs(character, Day, recipe ?? Recipe(), "drinking coffee by a window", Platform.Fanvue, null, null,
            niches ?? [], shown ?? [], null), new Random(1));

    [Fact]
    public void Prompt_always_describes_an_adult_of_at_least_25_and_carries_youth_negatives()
    {
        var spec = Build(June(age: 22));
        Assert.StartsWith("25 year old adult woman", spec.Positive, StringComparison.Ordinal);
        Assert.All(PromptBuilder.AgeSafetyNegatives, n => Assert.Contains(n, spec.Negative, StringComparison.Ordinal));
    }

    [Fact]
    public void Older_age_band_is_used_as_given_but_younger_bands_are_not()
    {
        var bands = ArchetypeDimension.Create("Age band", "", ["25-29", "40s"]);
        var june = June(age: 41);
        june.SetDimension(bands, "40s");
        Assert.StartsWith("adult woman in her 40s", Build(june).Positive, StringComparison.Ordinal);

        var young = June(age: 26);
        young.SetDimension(bands, "25-29");
        Assert.StartsWith("26 year old adult woman", Build(young).Positive, StringComparison.Ordinal);
    }

    [Fact]
    public void Framing_and_scene_come_before_the_appearance_and_content_focus_is_left_out()
    {
        var june = June();
        june.SetDimension(ArchetypeDimension.Create("Focus", "", ["full body", "feet"]), "full body");
        var spec = Build(june);
        Assert.StartsWith("25 year old adult woman, waist-up, drinking coffee by a window, green eyes", spec.Positive, StringComparison.Ordinal);
        Assert.DoesNotContain("full body", spec.Positive, StringComparison.Ordinal);
    }

    [Fact]
    public void Faceless_close_ups_leave_out_face_and_hair_traits()
    {
        var june = June();
        june.AppearanceOn(Day)!.SetFixedTraits(["green eyes", "light olive skin", "scar through the left eyebrow"]);
        var recipe = Domain.Content.Recipe.Create("Forearm", ContentType.FeedPost, "{character} gripping a barbell", null, "extreme close-up of forearm and hand", [], [], 1, Explicitness.SfwOnly, [Platform.Fanvue], "wf");
        var spec = PromptBuilder.Build(new PromptInputs(june, Day, recipe, "gripping a barbell", Platform.Fanvue, null, null, [], new Dictionary<Guid, bool>(), null), new Random(1));

        Assert.DoesNotContain("auburn hair", spec.Positive, StringComparison.Ordinal);
        Assert.DoesNotContain("green eyes", spec.Positive, StringComparison.Ordinal);
        Assert.DoesNotContain("eyebrow", spec.Positive, StringComparison.Ordinal);
        Assert.Contains("light olive skin", spec.Positive, StringComparison.Ordinal);
        Assert.Contains("left inner forearm", spec.Positive, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("portrait", spec.Negative, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{character} drinking coffee, wearing {outfit}, {location}", "red sweater", "a cafe", "the woman drinking coffee, wearing red sweater, a cafe")]
    [InlineData("{character} drinking coffee, wearing {outfit}, {location}", null, null, "the woman drinking coffee")]
    [InlineData("{character}'s right forearm", null, null, "her right forearm")]
    public void Scene_placeholders_are_filled(string template, string? outfit, string? location, string expected) =>
        Assert.Equal(expected, PromptBuilder.FillScene(template, outfit, location));

    [Fact]
    public void Description_is_used_when_there_are_no_fixed_traits()
    {
        var june = June();
        june.AppearanceOn(Day)!.SetFixedTraits([]);
        Assert.Contains("auburn hair, freckles", Build(june).Positive, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Small wave tattoo on the outer left ankle", BodyRegion.Feet)]
    [InlineData("MEMENTO tattooed across the right-hand knuckles", BodyRegion.Hands)]
    [InlineData("Fine-line mountain tattoo on the inside of the right forearm", BodyRegion.RightArm)]
    [InlineData("Heart-shaped birthmark on the right hip", BodyRegion.Hips)]
    [InlineData("Moth tattoo on the sternum", BodyRegion.Chest)]
    [InlineData("Small scar through the left eyebrow", BodyRegion.Face)]
    [InlineData("Natural black curly hair", BodyRegion.Hair)]
    [InlineData("Deep brown skin", BodyRegion.None)]
    [InlineData("Athletic muscular build", BodyRegion.None)]
    public void Traits_are_placed_on_the_body(string trait, BodyRegion region) =>
        Assert.Equal(region, BodyRegions.OfTrait(trait));

    [Theory]
    [InlineData("close-up of hands, no face", BodyRegion.Hands, BodyRegion.Feet | BodyRegion.Face)]
    [InlineData("close up of feet and ankles", BodyRegion.Feet, BodyRegion.Hands | BodyRegion.Face)]
    [InlineData("full body, left side view", BodyRegion.LeftArm | BodyRegion.Face, BodyRegion.RightArm)]
    [InlineData("full body, right side view", BodyRegion.Hips | BodyRegion.RightLeg, BodyRegion.LeftLeg)]
    [InlineData("from behind, back view, waist-up", BodyRegion.Back | BodyRegion.Hair, BodyRegion.Face | BodyRegion.Feet)]
    [InlineData("waist-up, phone selfie", BodyRegion.Face | BodyRegion.Arms, BodyRegion.Feet | BodyRegion.Legs)]
    [InlineData("full body mirror selfie, phone covering face", BodyRegion.Hair | BodyRegion.Legs, BodyRegion.Face)]
    [InlineData("legs and boots, cropped at the waist, no face", BodyRegion.Legs | BodyRegion.Feet, BodyRegion.Face | BodyRegion.Arms)]
    public void Shots_show_the_right_regions(string framing, BodyRegion shown, BodyRegion hidden)
    {
        var visible = BodyRegions.Visible(framing);
        Assert.Equal(shown, visible & shown);
        Assert.Equal(BodyRegion.None, visible & hidden);
    }

    [Fact]
    public void A_hand_close_up_leaves_out_foot_traits_and_blocks_invented_tattoos()
    {
        var june = June();
        june.AppearanceOn(Day)!.SetFixedTraits(["light olive skin", "thin silver toe ring on the right foot"]);
        var recipe = Domain.Content.Recipe.Create("Clay", ContentType.FeedPost, "{character}'s hands shaping clay", null, "close-up of hands, no face", [], [], 1, Explicitness.SfwOnly, [Platform.Fanvue], "wf");
        var spec = PromptBuilder.Build(new PromptInputs(june, Day, recipe, "{character}'s hands shaping clay", Platform.Fanvue, null, null, [], new Dictionary<Guid, bool>(), null), new Random(1));

        Assert.DoesNotContain("toe ring", spec.Positive, StringComparison.Ordinal);
        Assert.DoesNotContain("forearm", spec.Positive, StringComparison.Ordinal); // the left forearm tattoo isn't in a hands-only shot
        Assert.Contains("(light olive skin:1.3)", spec.Positive, StringComparison.Ordinal);
        Assert.Contains("tattoos", spec.Negative, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("waist-up, phone selfie", false)]
    [InlineData("close-up of her face", false)]
    [InlineData("extreme close-up of forearm and hand", true)]
    [InlineData("feet on wet sand, close up", true)]
    [InlineData("full body, no face, cropped at the neck", true)]
    public void Detects_framings_that_exclude_the_face(string framing, bool faceless) =>
        Assert.Equal(faceless, PromptBuilder.ExcludesFace(framing));

    [Fact]
    public void Appearance_traits_marks_and_models_come_from_the_version_on_the_date()
    {
        var spec = Build(June());
        Assert.DoesNotContain("auburn hair, freckles", spec.Positive, StringComparison.Ordinal); // prose only without fixed traits
        Assert.Contains("green eyes", spec.Positive, StringComparison.Ordinal);
        Assert.Contains("left inner forearm", spec.Positive, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("sdxl-base-1.0", spec.BaseModelKey);
        Assert.Equal(["june-v1"], spec.LoraKeys);
        Assert.Contains("nude", spec.Negative, StringComparison.Ordinal);
    }

    [Fact]
    public void Hard_face_rule_hides_the_face()
    {
        var june = June();
        var rule = june.AddVisibilityRule("face", RuleStrictness.Hard, 0);
        rule.ConfigurePrompting("face out of frame", ["face", "eyes"], []);
        var spec = Build(june, shown: new() { [rule.Id] = true });
        Assert.True(spec.FaceMustBeHidden);
        Assert.False(spec.FaceShownAllowed);
        Assert.Contains("face out of frame", spec.Positive, StringComparison.Ordinal);
    }

    [Fact]
    public void Relaxed_soft_rule_uses_an_allowed_framing()
    {
        var june = June();
        var rule = june.AddVisibilityRule("face", RuleStrictness.Soft, 0.1);
        rule.ConfigurePrompting("face out of frame", ["face"], ["face partly hidden by hair"]);
        var spec = Build(june, shown: new() { [rule.Id] = true });
        Assert.True(spec.FaceShownAllowed);
        Assert.Contains("face partly hidden by hair", spec.Positive, StringComparison.Ordinal);
        Assert.DoesNotContain("face out of frame", spec.Positive, StringComparison.Ordinal);
    }

    [Fact]
    public void Unapproved_niches_add_nothing()
    {
        var niche = Niche.Create("Gym", "fitness", NicheFocus.Aesthetic, ["gym mirror"], [], "", Explicitness.SfwOnly, Explicitness.SfwOnly, [Platform.Fanvue]);
        Assert.DoesNotContain("gym mirror", Build(June(), niches: [new NicheForPrompt(niche, 8, null)]).Positive, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_appearance_version_is_an_error() =>
        Assert.Throws<DomainRuleException>(() => Build(Character.Create("Empty", 30, "UTC", PersonaMode.Shy)));
    [Fact]
    public void Figure_traits_lead_the_prompt_only_when_in_frame()
    {
        var june = June(30);
        june.AppearanceOn(Day)!.SetFixedTraits(["Pale skin", "Very large natural bust", "Wide hips and a round butt", "green eyes"]);
        Recipe Framed(string framing) =>
            Domain.Content.Recipe.Create("R", ContentType.FeedPost, "{character} in her room", null, framing, [], [], 1, Explicitness.SfwOnly, [Platform.Fanvue], "qwen-image-v1");

        var full = Build(june, Framed("full body")).Positive;
        Assert.StartsWith($"{PromptBuilder.AgeTerm(june)} with very large natural bust and wide hips and a round butt and pale skin,", full, StringComparison.Ordinal);
        Assert.Equal(2, full.Split("natural bust").Length);

        var hands = Build(june, Framed("close-up of hands, no face")).Positive;
        Assert.DoesNotContain("bust", hands, StringComparison.Ordinal);
        Assert.StartsWith($"{PromptBuilder.AgeTerm(june)} with pale skin,", hands, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sdxl-character-v2", true)]
    [InlineData("qwen-image-v1", false)]
    [InlineData("qwen-image-v2", false)]
    public void Skin_tone_leads_the_prompt_and_is_weighted_only_for_sdxl(string workflow, bool weighted)
    {
        var june = June(30);
        june.AppearanceOn(Day)!.SetFixedTraits(["Deep brown skin", "green eyes"]);
        var recipe = Domain.Content.Recipe.Create("Coffee", ContentType.FeedPost, "{character} with coffee", null, "waist-up", [], [], 1, Explicitness.SfwOnly, [Platform.Fanvue], workflow);

        var positive = Build(june, recipe).Positive;

        Assert.StartsWith($"{PromptBuilder.AgeTerm(june)} with deep brown skin,", positive, StringComparison.Ordinal);
        Assert.Equal(weighted, positive.Contains("(Deep brown skin:1.3)", StringComparison.Ordinal));
        Assert.DoesNotContain("(", positive.Replace("(Deep brown skin:1.3)", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }
}

public sealed class CharacterWizardTests
{
    private readonly CharacterWizard _wizard = new(new MockChatModelProvider(), new WellbeingPolicyEngine(new WellbeingOptions(), TimeProvider.System));

    [Fact]
    public async Task Mock_draft_parses_validates_and_creates_a_draft_character()
    {
        var result = await _wizard.DraftAsync("a supportive gym girl", CancellationToken.None);
        Assert.True(result.Succeeded, string.Join("; ", result.Problems));
        var character = _wizard.Create(result.Draft!, new DateOnly(2027, 1, 1), []);
        Assert.Equal(CharacterStatus.Draft, character.Status);
        Assert.Single(character.AppearanceVersions);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{ broken")]
    public void Unparseable_answers_give_no_draft(string raw) => Assert.Null(CharacterWizard.Parse(raw));

    [Fact]
    public void Underage_or_youth_coded_drafts_are_refused()
    {
        var draft = CharacterWizard.Parse(MockChatModelProvider.MockDraft)!;
        draft.CanonAge = 19;
        draft.ShortBio = "a cute schoolgirl";
        var problems = _wizard.Validate(draft);
        Assert.Contains(problems, p => p.Contains("at least", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Youth", StringComparison.Ordinal));
        Assert.Throws<DomainRuleException>(() => _wizard.Create(draft, new DateOnly(2027, 1, 1), []));
    }

}
