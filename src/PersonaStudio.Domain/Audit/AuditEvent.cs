using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Audit;

public enum AuditCategory
{
    Generation = 1,
    SafetyBlock = 2,
    Approval = 3,
    Publication = 4,
    Message = 5,
    Protection = 6,
    Authentication = 7,
    Operations = 8,
    DataDeletion = 9,
}

/// <summary>
/// Append-only audit record (PRD §9.3). Never stores explicit text — only references — and never
/// stores the full text of blocked prompts.
/// </summary>
public sealed class AuditEvent : Entity
{
    private AuditEvent()
    {
    }

    public DateTimeOffset OccurredAt { get; private set; }

    public AuditCategory Category { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string Actor { get; private set; } = string.Empty;

    public string? SubjectType { get; private set; }

    public Guid? SubjectId { get; private set; }

    /// <summary>Non-sensitive details (JSON).</summary>
    public string? DetailsJson { get; private set; }

    public static AuditEvent Create(DateTimeOffset at, AuditCategory category, string action, string actor, string? subjectType = null, Guid? subjectId = null, string? detailsJson = null) => new()
    {
        OccurredAt = at,
        Category = category,
        Action = action,
        Actor = actor,
        SubjectType = subjectType,
        SubjectId = subjectId,
        DetailsJson = detailsJson,
    };
}
