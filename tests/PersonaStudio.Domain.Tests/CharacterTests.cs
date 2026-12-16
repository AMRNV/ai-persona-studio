using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Tests;

public class CharacterTests
{
    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(20)]
    public void Canon_age_below_21_is_rejected(int age) =>
        Assert.Throws<DomainRuleException>(() => Character.Create("Test", age, "UTC", PersonaMode.Supportive));

    [Fact]
    public void Appearance_on_a_date_is_the_latest_version_started_on_or_before_it()
    {
        var c = Character.Create("Maya", 28, "America/Edmonton", PersonaMode.Supportive);
        c.AddAppearanceVersion(new DateOnly(2027, 1, 1), "base");
        c.AddAppearanceVersion(new DateOnly(2027, 3, 1), "new forearm tattoo");

        Assert.Null(c.AppearanceOn(new DateOnly(2026, 12, 31)));
        Assert.Equal("base", c.AppearanceOn(new DateOnly(2027, 2, 28))!.Description);
        Assert.Equal("new forearm tattoo", c.AppearanceOn(new DateOnly(2027, 3, 1))!.Description);
    }

    [Fact]
    public void Activation_requires_an_appearance_version()
    {
        var c = Character.Create("June", 34, "America/Vancouver", PersonaMode.Teasing);
        Assert.Throws<DomainRuleException>(c.Activate);

        c.AddAppearanceVersion(new DateOnly(2027, 1, 1), "base");
        c.Activate();
        Assert.True(c.CanPublishOrSell);
    }

    [Fact]
    public void Retiring_character_stops_publishing_and_selling()
    {
        var c = Character.Create("Vex", 31, "America/Toronto", PersonaMode.Domme);
        c.AddAppearanceVersion(new DateOnly(2027, 1, 1), "base");
        c.Activate();

        c.BeginRetirement();
        Assert.False(c.CanPublishOrSell);
        c.CompleteRetirement();
        Assert.Equal(CharacterStatus.Retired, c.Status);
    }

    [Fact]
    public void Body_marks_keep_their_side_in_the_prompt()
    {
        var c = Character.Create("Maya", 28, "UTC", PersonaMode.Supportive);
        var v = c.AddAppearanceVersion(new DateOnly(2027, 1, 1), "base");
        var mark = v.AddBodyMark(BodyMarkType.Tattoo, "inner forearm", BodySide.Right, "fine-line mountain range tattoo");

        Assert.Equal("fine-line mountain range tattoo on the right inner forearm", mark.ToPromptFragment());
    }

    [Fact]
    public void Mutable_trait_rules_allow_only_listed_values()
    {
        var c = Character.Create("Vex", 31, "UTC", PersonaMode.Domme);
        var v = c.AddAppearanceVersion(new DateOnly(2027, 1, 1), "base");
        v.AllowMutableValues("hair colour", "black", "black with bleached streak");

        Assert.True(v.IsAllowed("hair colour", "Black"));
        Assert.False(v.IsAllowed("hair colour", "blonde"));
        Assert.False(v.IsAllowed("eye colour", "green"));
    }

    [Fact]
    public void Personality_sliders_are_0_to_10()
    {
        var c = Character.Create("Maya", 28, "UTC", PersonaMode.Supportive);
        c.SetPersonalityTrait("warmth", 9);
        Assert.Throws<DomainRuleException>(() => c.SetPersonalityTrait("sarcasm", 11));
    }
}
