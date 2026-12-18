using Microsoft.AspNetCore.Components.Authorization;
using PersonaStudio.Domain.Common;
using PersonaStudio.Infrastructure.Generation;

namespace PersonaStudio.Web.Services;

/// <summary>
/// Runs one operator action in its own DI scope, so each action gets a fresh DbContext (Blazor Server
/// circuits are long-lived), and turns domain rule failures into a message for the page.
/// </summary>
public sealed class StudioScope(IServiceScopeFactory scopes, AuthenticationStateProvider auth)
{
    public async Task<string> OperatorAsync() =>
        (await auth.GetAuthenticationStateAsync()).User.Identity?.Name ?? "operator";

    public async Task<(T? Result, string? Error)> RunAsync<T>(Func<ContentStudio, string, Task<T>> action)
    {
        var by = await OperatorAsync();
        using var scope = scopes.CreateScope();
        try
        {
            return (await action(scope.ServiceProvider.GetRequiredService<ContentStudio>(), by), null);
        }
        catch (DomainRuleException ex)
        {
            return (default, ex.Message);
        }
    }

    public async Task<string?> RunAsync(Func<ContentStudio, string, Task> action)
    {
        var (_, error) = await RunAsync<bool>(async (studio, by) =>
        {
            await action(studio, by);
            return true;
        });
        return error;
    }
}

public static class Ui
{
    /// <summary>Splits comma- or newline-separated input into trimmed values.</summary>
    public static List<string> Split(string? text) =>
        [.. (text ?? string.Empty).Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public static List<string> Lines(string? text) =>
        [.. (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public static string Join(IEnumerable<string> values) => string.Join(", ", values);

    public static string JoinLines(IEnumerable<string> values) => string.Join("\n", values);

    /// <summary>In demo mode stores hand out memory:// URLs the browser can't load.</summary>
    public static bool CanDisplay(Uri? url) => url is not null && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp);
}
