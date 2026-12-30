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
        Assert.StartsWith("25 year old adult woman, waist-up, drinking coffee by a window, auburn hair", spec.Positive, StringComparison.Ordinal);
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
        Assert.Contains("auburn hair, freckles", spec.Positive, StringComparison.Ordinal);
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
