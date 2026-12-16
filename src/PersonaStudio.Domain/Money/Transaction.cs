using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Money;

public enum TransactionKind
{
    Subscription = 1,
    PayPerView = 2,
    Tip = 3,
    CustomRequest = 4,
    Refund = 5,
    Chargeback = 6,
    BrandDeal = 7,
    Affiliate = 8,
}

/// <summary>
/// A money movement. Stores the original currency and the rate used, so caps (CAD) and tax reports
/// stay reproducible (PRD §8.6). Refunds/chargebacks are negative and reduce the fan's spend.
/// </summary>
public sealed class Transaction : Entity
{
    private Transaction()
    {
    }

    /// <summary>Null for brand/affiliate income or after a deletion request removed the fan identity.</summary>
    public Guid? PersonId { get; private set; }

    /// <summary>Random token kept after identity removal so tax records stay consistent (PRD §9.6).</summary>
    public Guid? AnonymisedToken { get; private set; }

    public Guid CharacterId { get; private set; }

    public TransactionKind Kind { get; private set; }

    public decimal AmountOriginal { get; private set; }

    public string Currency { get; private set; } = "CAD";

    public decimal FxRateToCad { get; private set; } = 1m;

    public decimal AmountCad => Math.Round(AmountOriginal * FxRateToCad, 2);

    public DateTimeOffset OccurredAt { get; private set; }

    public bool CountsTowardFanSpend => PersonId is not null && Kind is not (TransactionKind.BrandDeal or TransactionKind.Affiliate);

    public static Transaction Record(Guid? personId, Guid characterId, TransactionKind kind, decimal amount, string currency, decimal fxRateToCad, DateTimeOffset occurredAt)
    {
        if (fxRateToCad <= 0)
        {
            throw new DomainRuleException("Exchange rate must be positive.");
        }

        if (currency.Length != 3)
        {
            throw new DomainRuleException("Currency must be an ISO 4217 code.");
        }

        var isReversal = kind is TransactionKind.Refund or TransactionKind.Chargeback;
        var signed = isReversal ? -Math.Abs(amount) : Math.Abs(amount);

        return new Transaction
        {
            PersonId = personId,
            CharacterId = characterId,
            Kind = kind,
            AmountOriginal = signed,
            Currency = currency.ToUpperInvariant(),
            FxRateToCad = fxRateToCad,
            OccurredAt = occurredAt,
        };
    }

    /// <summary>Deletion request: keep the amounts for tax, drop who paid (PRD §9.6).</summary>
    public void RemoveFanIdentity(Guid anonymisedToken)
    {
        PersonId = null;
        AnonymisedToken = anonymisedToken;
    }
}
