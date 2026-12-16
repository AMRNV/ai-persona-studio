using PersonaStudio.Domain.Audit;

namespace PersonaStudio.Application.Abstractions;

public interface IAuditLog
{
    Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken);
}
