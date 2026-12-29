using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using PersonaStudio.Infrastructure.Persistence;

namespace PersonaStudio.Web.Security;

/// <summary>
/// ADR-0009: every app page needs a signed-in operator whose session was established with 2-factor
/// login (Identity adds the <c>amr=mfa</c> claim after a TOTP or recovery-code sign-in).
/// </summary>
public static class OperatorPolicy
{
    public const string Name = "Operator";

    public static bool SignedInWithTwoFactor(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.HasClaim("amr", "mfa");

    public static AuthorizationBuilder AddOperatorPolicy(this AuthorizationBuilder builder) =>
        builder.AddPolicy(Name, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(ctx => SignedInWithTwoFactor(ctx.User)));
}

/// <summary>
/// Sends a signed-in operator without a 2-factor session to the authenticator setup page. Account
/// pages, static files and webhooks stay reachable.
/// </summary>
public sealed class RequireTwoFactorMiddleware(RequestDelegate next)
{
    private static readonly string[] OpenPrefixes = ["/Account", "/_framework", "/_blazor", "/_content", "/webhooks", "/healthz", "/not-found", "/Error"];

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var user = context.User;

        if (user.Identity?.IsAuthenticated == true
            && !OperatorPolicy.SignedInWithTwoFactor(user)
            && !OpenPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase))
            && !Path.HasExtension(path.Value))
        {
            // 2FA already set up but this session skipped the code (e.g. an older session): sign it out and ask
            // for the code. Otherwise the operator has yet to set up the authenticator.
            var users = context.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.GetUserAsync(user) is { TwoFactorEnabled: true })
            {
                await context.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>().SignOutAsync();
                context.Response.Redirect("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(path.Value ?? "/"));
                return;
            }

            context.Response.Redirect("/Account/Manage/TwoFactorAuthentication?setupRequired=true");
            return;
        }

        await next(context);
    }
}

public sealed class OperatorAccountOptions
{
    public const string SectionName = "Operator";

    public string? Email { get; set; }

    /// <summary>From Key Vault / user-secrets only. Used once, to create the account.</summary>
    public string? InitialPassword { get; set; }
}

public static class OperatorSeeder
{
    /// <summary>Creates the single operator account if none exists. Public registration is disabled.</summary>
    public static async Task SeedAsync(IServiceProvider services, OperatorAccountOptions options, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(options.Email) || string.IsNullOrWhiteSpace(options.InitialPassword))
        {
            return;
        }

        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (users.Users.Any())
        {
            return;
        }

        var user = new ApplicationUser { UserName = options.Email, Email = options.Email, EmailConfirmed = true, LockoutEnabled = true };
        var result = await users.CreateAsync(user, options.InitialPassword);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Could not create the operator account: " + string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        logger.LogInformation("Operator account created. Set up the authenticator app at first login.");
    }
}
