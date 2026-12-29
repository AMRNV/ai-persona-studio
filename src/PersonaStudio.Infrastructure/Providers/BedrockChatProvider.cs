using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using PersonaStudio.Application.Abstractions;

namespace PersonaStudio.Infrastructure.Providers;

/// <summary>
/// Chat models on Amazon Bedrock through the Converse API (ADR-0006). Uses the app's AWS credentials, the same
/// IAM user as the NSFW bucket, so there's no separate API key. A role's Model is a Bedrock model or
/// inference-profile ID.
/// </summary>
public sealed class BedrockChatProvider(IAmazonBedrockRuntime bedrock, ChatModelOptions options) : IChatModelProvider
{
    public async Task<string> CompleteAsync(ChatModelRole role, IReadOnlyList<ChatTurn> conversation, CancellationToken cancellationToken)
    {
        if (!options.Roles.TryGetValue(role, out var endpoint) || string.IsNullOrWhiteSpace(endpoint.Model))
        {
            throw new InvalidOperationException($"No chat model configured for role {role}.");
        }

        var request = new ConverseRequest
        {
            ModelId = endpoint.Model,
            System = [.. conversation.Where(t => IsRole(t, "system")).Select(t => new SystemContentBlock { Text = t.Content })],
            Messages = ToMessages(conversation.Where(t => !IsRole(t, "system"))),
            InferenceConfig = new InferenceConfiguration { MaxTokens = endpoint.MaxTokens },
        };

        ConverseResponse response;
        try
        {
            response = await bedrock.ConverseAsync(request, cancellationToken);
        }
        catch (AmazonServiceException ex)
        {
            // Callers treat InvalidOperationException as "model unavailable" (the wizard shows it, safety layer 2
            // fails closed), so AWS errors such as missing model access surface with their reason.
            throw new InvalidOperationException($"Bedrock refused the request for {endpoint.Model}: {ex.ErrorCode} {ex.Message}", ex);
        }

        if (response.StopReason == StopReason.Max_tokens)
        {
            throw new InvalidOperationException($"The reply from {endpoint.Model} was cut off at {endpoint.MaxTokens} tokens. Raise MaxTokens for this role.");
        }

        if (response.StopReason == StopReason.Content_filtered || response.StopReason == StopReason.Guardrail_intervened)
        {
            throw new InvalidOperationException($"{endpoint.Model} refused the request (its content filter). Use a model without one for this role.");
        }

        var text = string.Concat(response.Output?.Message?.Content?.Select(c => c.Text ?? string.Empty) ?? []);
        return text.Length > 0 ? text : throw new InvalidOperationException($"Chat model returned no text (stop reason {response.StopReason}).");
    }

    // Converse wants alternating user/assistant turns starting with the user: consecutive turns of the same
    // role are merged.
    private static List<Message> ToMessages(IEnumerable<ChatTurn> turns)
    {
        var messages = new List<Message>();
        foreach (var turn in turns)
        {
            var role = IsRole(turn, "assistant") ? ConversationRole.Assistant : ConversationRole.User;
            if (messages.Count == 0 && role == ConversationRole.Assistant)
            {
                messages.Add(new Message { Role = ConversationRole.User, Content = [new ContentBlock { Text = "(conversation start)" }] });
            }

            if (messages.Count > 0 && messages[^1].Role == role)
            {
                messages[^1].Content.Add(new ContentBlock { Text = turn.Content });
            }
            else
            {
                messages.Add(new Message { Role = role, Content = [new ContentBlock { Text = turn.Content }] });
            }
        }

        return messages;
    }

    private static bool IsRole(ChatTurn turn, string role) => string.Equals(turn.Role, role, StringComparison.OrdinalIgnoreCase);
}
