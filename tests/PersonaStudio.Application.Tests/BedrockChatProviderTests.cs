using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Infrastructure.Providers;

namespace PersonaStudio.Application.Tests;

public sealed class BedrockChatProviderTests
{
    private ConverseRequest? _sent;

    private BedrockChatProvider Provider(string replyText, string model = "test.model-v1", string stopReason = "end_turn")
    {
        var bedrock = Fake.Create<IAmazonBedrockRuntime>(new()
        {
            ["ConverseAsync"] = args =>
            {
                _sent = (ConverseRequest)args[0]!;
                return Task.FromResult(new ConverseResponse
                {
                    Output = new ConverseOutput { Message = new Message { Role = ConversationRole.Assistant, Content = [new ContentBlock { Text = replyText }] } },
                    StopReason = new StopReason(stopReason),
                });
            },
        });
        var options = new ChatModelOptions { Provider = "Bedrock", Roles = { [ChatModelRole.SafetyClassifier] = new ChatModelEndpoint { Model = model, MaxTokens = 200 } } };
        return new BedrockChatProvider(bedrock, options);
    }

    [Fact]
    public async Task Sends_system_prompt_separately_and_returns_the_reply()
    {
        var reply = await Provider("{\"labels\":[]}").CompleteAsync(
            ChatModelRole.SafetyClassifier,
            [new ChatTurn("system", "Label this prompt."), new ChatTurn("user", "a lake at sunrise")],
            CancellationToken.None);

        Assert.Equal("{\"labels\":[]}", reply);
        Assert.Equal("test.model-v1", _sent!.ModelId);
        Assert.Equal("Label this prompt.", Assert.Single(_sent.System).Text);
        var message = Assert.Single(_sent.Messages);
        Assert.Equal(ConversationRole.User, message.Role);
        Assert.Equal("a lake at sunrise", Assert.Single(message.Content).Text);
        Assert.Equal(200, _sent.InferenceConfig.MaxTokens);
    }

    [Fact]
    public async Task Merges_consecutive_turns_and_starts_with_the_user()
    {
        await Provider("ok").CompleteAsync(
            ChatModelRole.SafetyClassifier,
            [new ChatTurn("assistant", "hi"), new ChatTurn("user", "one"), new ChatTurn("user", "two"), new ChatTurn("assistant", "reply")],
            CancellationToken.None);

        Assert.Equal([ConversationRole.User, ConversationRole.Assistant, ConversationRole.User, ConversationRole.Assistant], _sent!.Messages.Select(m => m.Role));
        Assert.Equal(["one", "two"], _sent.Messages[2].Content.Select(c => c.Text));
    }

    [Fact]
    public async Task Empty_reply_throws_so_callers_fail_closed()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Provider(string.Empty).CompleteAsync(ChatModelRole.SafetyClassifier, [new ChatTurn("user", "x")], CancellationToken.None));
    }

    [Fact]
    public async Task Aws_errors_become_InvalidOperationException_with_the_reason()
    {
        var bedrock = Fake.Create<IAmazonBedrockRuntime>(new()
        {
            ["ConverseAsync"] = _ => Task.FromException<ConverseResponse>(new AccessDeniedException("You don't have access to the model.") { ErrorCode = "AccessDeniedException" }),
        });
        var provider = new BedrockChatProvider(bedrock, new ChatModelOptions { Roles = { [ChatModelRole.Drafting] = new ChatModelEndpoint { Model = "m" } } });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.CompleteAsync(ChatModelRole.Drafting, [new ChatTurn("user", "x")], CancellationToken.None));
        Assert.Contains("don't have access", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("max_tokens", "cut off")]
    [InlineData("content_filtered", "refused")]
    public async Task Truncated_or_filtered_replies_throw_with_the_reason(string stopReason, string expected)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Provider("{\"partial\":", stopReason: stopReason).CompleteAsync(ChatModelRole.SafetyClassifier, [new ChatTurn("user", "x")], CancellationToken.None));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unconfigured_role_throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Provider("ok").CompleteAsync(ChatModelRole.Drafting, [new ChatTurn("user", "x")], CancellationToken.None));
    }
}
