using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using PersonaStudio.Infrastructure.Persistence;
using Xunit;

namespace PersonaStudio.Application.Tests;

/// <summary>
/// The web app migrates at startup and refuses to when the model differs from the last migration.
/// Builds the context the way the app does (Identity options included) and compares it with the snapshot.
/// </summary>
public sealed class MigrationSnapshotTests
{
    [Fact]
    public void Snapshot_matches_the_model_the_web_app_builds()
    {
        var services = new ServiceCollection();
        services.AddIdentityCore<ApplicationUser>(DesignTimeDbContextFactory.ConfigureStores);
        services.AddDbContext<PersonaStudioDbContext>(o => o.UseSqlServer("Server=unused;Database=unused"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PersonaStudioDbContext>();

        var snapshot = (IMutableModel)db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var finalized = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot.FinalizeModel());
        var differences = db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(finalized.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());

        Assert.Empty(differences);
    }
}
