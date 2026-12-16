using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using PersonaStudio.Infrastructure.Webhooks;

namespace PersonaStudio.Web.Endpoints;

public sealed class MetaOptions
{
    public const string SectionName = "Meta";

    /// <summary>App secret used to verify webhook signatures (Key Vault).</summary>
    public string? AppSecret { get; set; }

    /// <summary>Token Meta echoes during webhook subscription verification.</summary>
    public string? VerifyToken { get; set; }
}

/// <summary>
/// Platform webhooks. No cookie auth; every payload is signature-checked (ADR-0009). Payloads are
/// handed to the worker queue in Phase 4; for now they're verified and acknowledged.
/// </summary>
public static class WebhookEndpoints
{
    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/webhooks").AllowAnonymous().DisableAntiforgery();

        // Platforms need the real status code (401/403), not the console's friendly not-found page.
        group.AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            {
                statusPages.Enabled = false;
            }

            return await next(context);
        });

        group.MapGet("/instagram", (
            [FromQuery(Name = "hub.mode")] string? mode,
            [FromQuery(Name = "hub.verify_token")] string? token,
            [FromQuery(Name = "hub.challenge")] string? challenge,
            MetaOptions meta) =>
            mode == "subscribe" && !string.IsNullOrEmpty(meta.VerifyToken) && token == meta.VerifyToken && challenge is not null
                ? Results.Text(challenge)
                : Results.StatusCode(StatusCodes.Status403Forbidden));

        group.MapPost("/instagram", async (HttpRequest request, MetaOptions meta, ILoggerFactory loggers) =>
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            var body = buffer.ToArray();

            if (!MetaSignatureVerifier.IsValid(body, request.Headers["X-Hub-Signature-256"], meta.AppSecret ?? string.Empty))
            {
                return Results.Unauthorized();
            }

            loggers.CreateLogger("Webhooks").LogInformation("Instagram webhook received ({Bytes} bytes).", body.Length);
            return Results.Ok();
        });

        return app;
    }
}
