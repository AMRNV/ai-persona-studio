using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Application.Messaging;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Common;
using PersonaStudio.Infrastructure.Providers;
using PersonaStudio.Infrastructure.Webhooks;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Safety.Tests;

public class MessageDispatcherTests
{
    private sealed class ListAuditLog : IAuditLog
    {
        public List<AuditEvent> Events { get; } = [];

        public Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Cleared_messages_reach_the_adapter_and_refusals_do_not()
    {
        var w = new TestWorld();
        var adapter = new MockPlatformAdapter(Platform.Fanvue, NullLogger<MockPlatformAdapter>.Instance);
        var audit = new ListAuditLog();
        var dispatcher = new MessageDispatcher(w.Engine, [adapter], audit, w.Time);

        var ok = await dispatcher.SendMessageAsync(w.Message("Great lift today!"), w.MessageContext(), CancellationToken.None);
        var refused = await dispatcher.SendMessageAsync(w.Message("Last chance, spoil me"), w.MessageContext(), CancellationToken.None);

        Assert.True(ok.Sent);
        Assert.False(refused.Sent);
        Assert.Contains(refused.Violations, v => v.Code == ViolationCodes.DarkPattern);
        Assert.Single(adapter.Sent);
        Assert.Equal(2, audit.Events.Count);
        Assert.Contains(audit.Events, e => e.Category == AuditCategory.SafetyBlock);
    }
}

public class MetaSignatureVerifierTests
{
    private const string Secret = "test-secret";

    [Fact]
    public void Valid_signature_is_accepted()
    {
        var body = Encoding.UTF8.GetBytes("{\"object\":\"instagram\"}");
        Assert.True(MetaSignatureVerifier.IsValid(body, MetaSignatureVerifier.Sign(body, Secret), Secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha1=abc")]
    [InlineData("sha256=00")]
    public void Missing_or_wrong_signature_is_rejected(string? header) =>
        Assert.False(MetaSignatureVerifier.IsValid(Encoding.UTF8.GetBytes("{}"), header, Secret));

    [Fact]
    public void Tampered_body_is_rejected()
    {
        var signature = MetaSignatureVerifier.Sign(Encoding.UTF8.GetBytes("{\"a\":1}"), Secret);
        Assert.False(MetaSignatureVerifier.IsValid(Encoding.UTF8.GetBytes("{\"a\":2}"), signature, Secret));
    }
}
