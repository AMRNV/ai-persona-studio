using System.Text.Json;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Application.Messaging;

public sealed record DispatchResult(bool Sent, IReadOnlyList<PolicyViolation> Violations, string? PlatformMessageId)
{
    public static DispatchResult Refused(IReadOnlyList<PolicyViolation> violations) => new(false, violations, null);
}

/// <summary>
/// The only path from the engine to a fan: evaluate with the policy engine, send the cleared value,
/// audit either way. Refused drafts go back to the operator queue with the reasons.
/// </summary>
public sealed class MessageDispatcher(
    WellbeingPolicyEngine policy,
    IEnumerable<IPlatformAdapter> adapters,
    IAuditLog audit,
    TimeProvider time)
{
    private readonly Dictionary<Domain.Common.Platform, IPlatformAdapter> _adapters = adapters.ToDictionary(a => a.Platform);

    public async Task<DispatchResult> SendMessageAsync(OutboundMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var decision = policy.EvaluateMessage(message, context);
        if (decision.Cleared is not { } cleared)
        {
            await AuditAsync(AuditCategory.SafetyBlock, "message-refused", message.FanId, decision.Violations, cancellationToken);
            return DispatchResult.Refused(decision.Violations);
        }

        var result = await Adapter(message.Platform).SendMessageAsync(cleared, cancellationToken);
        await AuditAsync(AuditCategory.Message, result.Succeeded ? "message-sent" : "message-failed", message.FanId, [], cancellationToken);
        return new DispatchResult(result.Succeeded, [], result.PlatformMessageId);
    }

    public async Task<DispatchResult> SendOfferAsync(SalesOffer offer, OfferContext context, CancellationToken cancellationToken)
    {
        var decision = policy.EvaluateOffer(offer, context);
        if (decision.Cleared is not { } cleared)
        {
            await AuditAsync(AuditCategory.SafetyBlock, "offer-refused", offer.FanId, decision.Violations, cancellationToken);
            return DispatchResult.Refused(decision.Violations);
        }

        var result = await Adapter(offer.Platform).SendOfferAsync(cleared, cancellationToken);
        await AuditAsync(AuditCategory.Message, result.Succeeded ? "offer-sent" : "offer-failed", offer.FanId, [], cancellationToken);
        return new DispatchResult(result.Succeeded, [], result.PlatformMessageId);
    }

    public async Task<DispatchResult> PublishAsync(PublishRequest request, PublishContext context, CancellationToken cancellationToken)
    {
        var decision = policy.EvaluatePublish(request, context);
        if (decision.Cleared is not { } cleared)
        {
            await AuditAsync(AuditCategory.SafetyBlock, "publish-refused", request.ContentItemId, decision.Violations, cancellationToken);
            return DispatchResult.Refused(decision.Violations);
        }

        var result = await Adapter(request.Platform).PublishAsync(cleared, cancellationToken);
        await AuditAsync(AuditCategory.Publication, result.Succeeded ? "published" : "publish-failed", request.ContentItemId, [], cancellationToken);
        return new DispatchResult(result.Succeeded, [], result.PlatformMessageId);
    }

    private IPlatformAdapter Adapter(Domain.Common.Platform platform) =>
        _adapters.TryGetValue(platform, out var adapter)
            ? adapter
            : throw new InvalidOperationException($"No adapter registered for {platform}.");

    private Task AuditAsync(AuditCategory category, string action, Guid subjectId, IReadOnlyList<PolicyViolation> violations, CancellationToken cancellationToken)
    {
        var details = violations.Count == 0 ? null : JsonSerializer.Serialize(violations.Select(v => v.Code));
        return audit.WriteAsync(AuditEvent.Create(time.GetUtcNow(), category, action, "engine", "subject", subjectId, details), cancellationToken);
    }
}
