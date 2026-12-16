using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Common;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Infrastructure.Providers;

/// <summary>Pretends to run ComfyUI jobs; every job succeeds with the planned rating.</summary>
public sealed class MockImageGenerationProvider : IImageGenerationProvider
{
    private readonly ConcurrentDictionary<string, ImageJob> _jobs = new(StringComparer.Ordinal);

    public string Name => "mock";

    public Task<string> SubmitAsync(ImageJob job, CancellationToken cancellationToken)
    {
        var id = $"mock-{Guid.NewGuid():N}";
        _jobs[id] = job;
        return Task.FromResult(id);
    }

    public Task<ImageJobResult> GetResultAsync(string jobId, CancellationToken cancellationToken) =>
        Task.FromResult(_jobs.TryGetValue(jobId, out var job)
            ? new ImageJobResult(jobId, ImageJobStatus.Succeeded, job.TargetRating, null)
            : new ImageJobResult(jobId, ImageJobStatus.Failed, null, "Unknown job."));
}

/// <summary>Canned replies for demo mode and tests.</summary>
public sealed class MockChatModelProvider : IChatModelProvider
{
    public Task<string> CompleteAsync(ChatModelRole role, IReadOnlyList<ChatTurn> conversation, CancellationToken cancellationToken) =>
        Task.FromResult(role switch
        {
            ChatModelRole.SafetyClassifier => "{\"labels\":[]}",
            ChatModelRole.Extraction => "[]",
            ChatModelRole.Judge => "{\"score\":1.0}",
            _ => "(mock reply) proud of you for checking in. drink some water and go for a walk today.",
        });
}

public sealed class ChatModelOptions
{
    public const string SectionName = "ChatModels";

    public Dictionary<ChatModelRole, ChatModelEndpoint> Roles { get; set; } = [];
}

public sealed class ChatModelEndpoint
{
    public Uri BaseUrl { get; set; } = new("http://localhost:8000/v1/");

    public string Model { get; set; } = string.Empty;

    /// <summary>Loaded from Key Vault / user-secrets, never committed.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>Any OpenAI-compatible chat-completions endpoint: OpenRouter, vLLM, … (ADR-0006).</summary>
public sealed class OpenAiCompatibleChatProvider(HttpClient http, ChatModelOptions options) : IChatModelProvider
{
    public async Task<string> CompleteAsync(ChatModelRole role, IReadOnlyList<ChatTurn> conversation, CancellationToken cancellationToken)
    {
        if (!options.Roles.TryGetValue(role, out var endpoint))
        {
            throw new InvalidOperationException($"No chat model configured for role {role}.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUrl, "chat/completions"))
        {
            Content = JsonContent.Create(new CompletionRequest(endpoint.Model, [.. conversation.Select(t => new CompletionMessage(t.Role, t.Content))])),
        };

        if (!string.IsNullOrEmpty(endpoint.ApiKey))
        {
            request.Headers.Authorization = new("Bearer", endpoint.ApiKey);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CompletionResponse>(cancellationToken);
        return body?.Choices.FirstOrDefault()?.Message.Content
               ?? throw new InvalidOperationException("Chat model returned no choices.");
    }

    private sealed record CompletionRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] CompletionMessage[] Messages);

    private sealed record CompletionMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record CompletionChoice([property: JsonPropertyName("message")] CompletionMessage Message);

    private sealed record CompletionResponse([property: JsonPropertyName("choices")] CompletionChoice[] Choices);
}

/// <summary>
/// Logs instead of contacting a platform. Used in demo mode, tests, and as the base for export mode.
/// Like every adapter, it only accepts policy-cleared values.
/// </summary>
public sealed class MockPlatformAdapter(Platform platform, ILogger<MockPlatformAdapter> logger) : IPlatformAdapter
{
    private readonly ConcurrentQueue<object> _sent = new();

    public Platform Platform { get; } = platform;

    public PlatformCapabilities Capabilities => PlatformCapabilities.Publish | PlatformCapabilities.SendMessage | PlatformCapabilities.SendPaidMedia;

    public IReadOnlyCollection<object> Sent => _sent;

    public Task<PlatformSendResult> SendMessageAsync(PolicyCleared<OutboundMessage> message, CancellationToken cancellationToken) =>
        Record(message.Value, $"message to fan {message.Value.FanId}");

    public Task<PlatformSendResult> SendOfferAsync(PolicyCleared<SalesOffer> offer, CancellationToken cancellationToken) =>
        Record(offer.Value, $"{offer.Value.Kind} offer CA${offer.Value.PriceCad} to fan {offer.Value.FanId}");

    public Task<PlatformSendResult> PublishAsync(PolicyCleared<PublishRequest> request, CancellationToken cancellationToken) =>
        Record(request.Value, $"post for content {request.Value.ContentItemId}");

    private Task<PlatformSendResult> Record(object value, string description)
    {
        _sent.Enqueue(value);
        logger.LogInformation("[mock {Platform}] {Description}", Platform, description);
        return Task.FromResult(new PlatformSendResult(true, $"mock-{Guid.NewGuid():N}", null));
    }
}
