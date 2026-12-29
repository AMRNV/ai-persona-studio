using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Azure.Identity;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PersonaStudio.Infrastructure;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Web.Components;
using PersonaStudio.Web.Components.Account;
using PersonaStudio.Web.Endpoints;
using PersonaStudio.Web.Security;

var builder = WebApplication.CreateBuilder(args);

// Secrets come from Key Vault in Azure (managed identity) and user-secrets locally (ADR-0002).
if (builder.Configuration["KeyVault:Uri"] is { Length: > 0 } vaultUri)
{
    builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());
}

// Sign-in cookies and anti-forgery tokens are protected with keys that must survive restarts and scale to
// zero: in Azure they live in a blob, wrapped by a Key Vault key. Locally the default key folder is fine.
if (builder.Configuration["DataProtection:BlobUri"] is { Length: > 0 } keysBlob
    && builder.Configuration["DataProtection:KeyUri"] is { Length: > 0 } wrappingKey)
{
    var credential = new DefaultAzureCredential();
    builder.Services.AddDataProtection()
        .SetApplicationName("persona-studio")
        .PersistKeysToAzureBlobStorage(new Uri(keysBlob), credential)
        .ProtectKeysWithAzureKeyVault(new Uri(wrappingKey), credential);
}

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddPersonaStudioCore(builder.Configuration);

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<PersonaStudio.Web.Services.StudioScope>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.AddAuthorizationBuilder().AddOperatorPolicy();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        DesignTimeDbContextFactory.ConfigureStores(options);
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Password.RequiredLength = 14;
    })
    .AddEntityFrameworkStores<PersonaStudioDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();
builder.Services.AddSingleton(builder.Configuration.GetSection(MetaOptions.SectionName).Get<MetaOptions>() ?? new MetaOptions());
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
builder.Services.AddHealthChecks();

// Azure Container Apps terminates TLS at its ingress and forwards the original scheme.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();

// Local dev and docker-compose migrate on start. In Azure, the deploy pipeline applies an idempotent
// migration script instead (Database:MigrateOnStartup stays false there).
if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<PersonaStudioDbContext>().Database.MigrateAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PersonaStudioDbContext>();
    if (await db.Database.CanConnectAsync())
    {
        await CatalogSeeder.SeedAsync(db, app.Services.GetRequiredService<ProviderModeInfo>().IsDemo, TimeProvider.System, CancellationToken.None);
    }
}

await OperatorSeeder.SeedAsync(
    app.Services,
    app.Configuration.GetSection(OperatorAccountOptions.SectionName).Get<OperatorAccountOptions>() ?? new OperatorAccountOptions(),
    app.Logger);

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAuthentication();
app.UseMiddleware<RequireTwoFactorMiddleware>();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapAdditionalIdentityEndpoints();
app.MapWebhookEndpoints();
app.MapHealthChecks("/healthz").AllowAnonymous();

await app.RunAsync();
