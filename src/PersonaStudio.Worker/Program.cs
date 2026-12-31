using Azure.Identity;
using PersonaStudio.Infrastructure;
using PersonaStudio.Worker;

var builder = Host.CreateApplicationBuilder(args);

if (builder.Configuration["KeyVault:Uri"] is { Length: > 0 } vaultUri)
{
    builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());
}

builder.Services.AddPersonaStudioCore(builder.Configuration);
builder.Services.AddSingleton<DatabaseActivity>();
builder.Services.AddHostedService<StandingRefreshService>();
builder.Services.AddHostedService<GenerationWorker>();

await builder.Build().RunAsync();
