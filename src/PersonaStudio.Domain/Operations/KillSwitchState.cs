namespace PersonaStudio.Domain.Operations;

/// <summary>
/// Global and per-character pause of all auto-sending and publishing (PRD §9.1c). Pending items stay queued.
/// </summary>
public sealed class KillSwitchState
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;

    public bool GlobalPause { get; private set; }

    public List<Guid> PausedCharacterIds { get; private set; } = [];

    public string? LastChangedBy { get; private set; }

    public DateTimeOffset? LastChangedAt { get; private set; }

    public bool IsPaused(Guid characterId) => GlobalPause || PausedCharacterIds.Contains(characterId);

    public void PauseAll(string by, DateTimeOffset at) => Change(by, at, () => GlobalPause = true);

    public void ResumeAll(string by, DateTimeOffset at) => Change(by, at, () => GlobalPause = false);

    public void PauseCharacter(Guid characterId, string by, DateTimeOffset at) => Change(by, at, () =>
    {
        if (!PausedCharacterIds.Contains(characterId))
        {
            PausedCharacterIds.Add(characterId);
        }
    });

    public void ResumeCharacter(Guid characterId, string by, DateTimeOffset at) =>
        Change(by, at, () => PausedCharacterIds.Remove(characterId));

    private void Change(string by, DateTimeOffset at, Action change)
    {
        change();
        LastChangedBy = by;
        LastChangedAt = at;
    }
}
