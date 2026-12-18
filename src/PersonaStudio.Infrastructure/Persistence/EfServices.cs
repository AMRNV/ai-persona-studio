using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Operations;

namespace PersonaStudio.Infrastructure.Persistence;

public sealed class EfAuditLog(PersonaStudioDbContext db) : IAuditLog
{
    public async Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        db.AuditEvents.Add(auditEvent);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class EfKillSwitch(PersonaStudioDbContext db) : IKillSwitch
{
    public async Task<KillSwitchState> GetAsync(CancellationToken cancellationToken)
    {
        var state = await db.KillSwitch.FirstOrDefaultAsync(cancellationToken);
        if (state is null)
        {
            state = new KillSwitchState();
            db.KillSwitch.Add(state);
            await db.SaveChangesAsync(cancellationToken);
        }

        return state;
    }
}

/// <summary>
/// Lets <c>dotnet ef</c> build the model without starting the web app. Identity shapes its tables from
/// <see cref="IdentityOptions"/>, so the factory supplies the same store options the web app uses;
/// otherwise migrations miss the passkey table and the app refuses to migrate at startup.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PersonaStudioDbContext>
{
    public PersonaStudioDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection();
        services.AddIdentityCore<ApplicationUser>(ConfigureStores);
        var options = new DbContextOptionsBuilder<PersonaStudioDbContext>()
            .UseSqlServer("Server=localhost;Database=PersonaStudio;Trusted_Connection=False;TrustServerCertificate=True")
            .UseApplicationServiceProvider(services.BuildServiceProvider())
            .Options;
        return new PersonaStudioDbContext(options);
    }

    /// <summary>Identity store options shared by the web app and migrations (schema v3: passkeys).</summary>
    public static void ConfigureStores(IdentityOptions options) =>
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
}
