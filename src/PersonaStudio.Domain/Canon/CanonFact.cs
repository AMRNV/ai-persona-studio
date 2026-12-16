using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Storage;

namespace PersonaStudio.Domain.Canon;

public enum CanonStatus
{
    Proposed = 1,
    Approved = 2,
    Banned = 3,
}

/// <summary>
/// Something a character said about herself ("my cat Moth"). Reviewed by the operator so she never
/// contradicts herself across fans (PRD §6.13).
/// </summary>
public sealed class CanonFact : Entity
{
    private CanonFact()
    {
    }

    public Guid CharacterId { get; private set; }

    /// <summary>SFW fact text. Explicit facts use <see cref="SensitiveText"/> instead.</summary>
    public string? Text { get; private set; }

    public SensitiveTextRef? SensitiveText { get; private set; }

    public CanonStatus Status { get; private set; } = CanonStatus.Proposed;

    public Guid? SourceConversationId { get; private set; }

    public static CanonFact Propose(Guid characterId, string? text, SensitiveTextRef? sensitive, Guid? sourceConversationId)
    {
        if (string.IsNullOrWhiteSpace(text) == (sensitive is null))
        {
            throw new DomainRuleException("A canon fact has either plain text or a sensitive-text reference.");
        }

        return new CanonFact
        {
            CharacterId = characterId,
            Text = text,
            SensitiveText = sensitive,
            SourceConversationId = sourceConversationId,
        };
    }

    public void Approve() => Status = CanonStatus.Approved;

    public void Ban() => Status = CanonStatus.Banned;
}
