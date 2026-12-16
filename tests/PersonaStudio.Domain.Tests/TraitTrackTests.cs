using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Tests;

public class TraitTrackTests
{
    private static readonly DateOnly Start = new(2027, 1, 1);

    private static TraitTrack BulkCutCycle(bool repeats)
    {
        var maya = Character.Create("Maya", 28, "UTC", PersonaMode.Supportive);
        var track = maya.AddTraitTrack("body fat", "%", 18m);
        track.AddPhase("Bulk", Start, 101, 18m, 22m);   // days 0..100
        track.AddPhase("Cut", null, 51, 22m, 13m);      // days 101..151
        track.SetRepeating(repeats);
        return track;
    }

    [Fact]
    public void Before_the_first_phase_the_base_value_applies() =>
        Assert.Equal(18m, BulkCutCycle(false).ValueOn(Start.AddDays(-1)));

    [Fact]
    public void Values_are_interpolated_within_a_phase()
    {
        var track = BulkCutCycle(false);
        Assert.Equal(18m, track.ValueOn(Start));
        Assert.Equal(20m, track.ValueOn(Start.AddDays(50)));
        Assert.Equal(22m, track.ValueOn(Start.AddDays(100)));
        Assert.Equal("Cut", track.PhaseOn(Start.AddDays(101))!.Value.Phase.Name);
        Assert.Equal(13m, track.ValueOn(Start.AddDays(151)));
    }

    [Fact]
    public void A_non_repeating_track_holds_its_last_value()
    {
        var track = BulkCutCycle(false);
        Assert.Null(track.PhaseOn(Start.AddDays(400)));
        Assert.Equal(13m, track.ValueOn(Start.AddDays(400)));
    }

    [Fact]
    public void A_repeating_track_cycles_bulk_and_cut()
    {
        var track = BulkCutCycle(true);
        const int cycle = 152;
        Assert.Equal("Bulk", track.PhaseOn(Start.AddDays(cycle))!.Value.Phase.Name);
        Assert.Equal(20m, track.ValueOn(Start.AddDays(cycle + 50)));
        Assert.Equal("Cut", track.PhaseOn(Start.AddDays((cycle * 3) + 120))!.Value.Phase.Name);
    }

    [Fact]
    public void Phases_must_follow_each_other_without_gaps()
    {
        var track = Character.Create("Maya", 28, "UTC", PersonaMode.Supportive).AddTraitTrack("muscle", "level", 7);
        track.AddPhase("Bulk", Start, 10, 7, 8);
        Assert.Throws<DomainRuleException>(() => track.AddPhase("Cut", Start.AddDays(20), 10, 8, 7));
    }
}
