using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Characters;

/// <summary>
/// A time-varying trait such as body-fat % or muscle level, with planned phases (PRD §6.3),
/// e.g. Bulk 16 wks 18→22 %, Cut 12 wks 22→13 %, repeating.
/// </summary>
public sealed class TraitTrack : Entity
{
    private readonly List<TraitPhase> _phases = [];

    private TraitTrack()
    {
    }

    internal TraitTrack(Guid characterId, string traitName, string unit, decimal baseValue)
    {
        CharacterId = characterId;
        TraitName = traitName;
        Unit = unit;
        BaseValue = baseValue;
    }

    public Guid CharacterId { get; private set; }

    public string TraitName { get; private set; } = string.Empty;

    public string Unit { get; private set; } = string.Empty;

    /// <summary>Value used before the first phase starts or when no phases exist.</summary>
    public decimal BaseValue { get; private set; }

    /// <summary>When true, the sequence of phases repeats forever (bulk → cut → bulk …).</summary>
    public bool Repeats { get; private set; }

    public IReadOnlyList<TraitPhase> Phases => _phases;

    /// <summary>Appends a phase directly after the previous one.</summary>
    public TraitPhase AddPhase(string name, DateOnly? start, int durationDays, decimal startValue, decimal endValue)
    {
        if (durationDays <= 0)
        {
            throw new DomainRuleException("A phase must last at least one day.");
        }

        DateOnly phaseStart;
        if (_phases.Count == 0)
        {
            phaseStart = start ?? throw new DomainRuleException("The first phase needs a start date.");
        }
        else
        {
            var last = _phases[^1];
            phaseStart = last.Start.AddDays(last.DurationDays);
            if (start is not null && start != phaseStart)
            {
                throw new DomainRuleException("Phases must follow each other without gaps or overlaps.");
            }
        }

        var phase = new TraitPhase(Id, _phases.Count, name, phaseStart, durationDays, startValue, endValue);
        _phases.Add(phase);
        return phase;
    }

    public void SetRepeating(bool repeats) => Repeats = repeats;

    /// <summary>The trait value on a date, linearly interpolated within the active phase.</summary>
    public decimal ValueOn(DateOnly date) => PhaseOn(date) is { } hit
        ? hit.Phase.ValueAtDay(hit.DayIntoPhase)
        : _phases.Count == 0 || date < _phases[0].Start ? BaseValue : _phases[^1].EndValue;

    /// <summary>The phase active on a date (and how many days into it), or null.</summary>
    public (TraitPhase Phase, int DayIntoPhase)? PhaseOn(DateOnly date)
    {
        if (_phases.Count == 0 || date < _phases[0].Start)
        {
            return null;
        }

        var ordered = _phases.OrderBy(p => p.Order).ToList();
        var cycleLength = ordered.Sum(p => p.DurationDays);
        var offset = date.DayNumber - ordered[0].Start.DayNumber;

        if (offset >= cycleLength)
        {
            if (!Repeats)
            {
                return null;
            }

            offset %= cycleLength;
        }

        foreach (var phase in ordered)
        {
            if (offset < phase.DurationDays)
            {
                return (phase, offset);
            }

            offset -= phase.DurationDays;
        }

        return null;
    }
}

public sealed class TraitPhase : Entity
{
    private TraitPhase()
    {
    }

    internal TraitPhase(Guid traitTrackId, int order, string name, DateOnly start, int durationDays, decimal startValue, decimal endValue)
    {
        TraitTrackId = traitTrackId;
        Order = order;
        Name = name;
        Start = start;
        DurationDays = durationDays;
        StartValue = startValue;
        EndValue = endValue;
    }

    public Guid TraitTrackId { get; private set; }

    public int Order { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Start of the phase in the first cycle.</summary>
    public DateOnly Start { get; private set; }

    public int DurationDays { get; private set; }

    public decimal StartValue { get; private set; }

    public decimal EndValue { get; private set; }

    public decimal ValueAtDay(int dayIntoPhase)
    {
        if (DurationDays == 1)
        {
            return EndValue;
        }

        var progress = Math.Clamp((decimal)dayIntoPhase / (DurationDays - 1), 0m, 1m);
        return Math.Round(StartValue + ((EndValue - StartValue) * progress), 2);
    }
}
