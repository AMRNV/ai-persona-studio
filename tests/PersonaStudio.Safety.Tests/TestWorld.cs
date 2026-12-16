using Microsoft.Extensions.Time.Testing;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Domain.Money;
using PersonaStudio.Domain.Operations;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Safety.Tests;

/// <summary>Shared fixtures: a clock at 18:00 UTC (fan daytime), a person past the new-fan period, a Fanvue fan.</summary>
internal sealed class TestWorld
{
    public static readonly DateTimeOffset Start = new(2027, 3, 15, 18, 0, 0, TimeSpan.Zero);

    public TestWorld(WellbeingOptions? options = null)
    {
        Time = new FakeTimeProvider(Start);
        Engine = new WellbeingPolicyEngine(options ?? new WellbeingOptions(), Time);
        Person = Person.FirstSeen(Start.AddDays(-60));
        Person.TimeZoneId = "UTC";
        Engine.Standing.Refresh(Person); // New -> Regular
        Fan = Fan.Link(Person.Id, Platform.Fanvue, "fv-123");
        Fan.RecordInbound(Start.AddMinutes(-5));
    }

    public FakeTimeProvider Time { get; }

    public WellbeingPolicyEngine Engine { get; }

    public Person Person { get; }

    public Fan Fan { get; }

    public Guid CharacterId { get; } = Guid.NewGuid();

    public KillSwitchState KillSwitch { get; } = new();

    public List<Transaction> Transactions { get; } = [];

    public void Spend(decimal cad, DateTimeOffset at, TransactionKind kind = TransactionKind.PayPerView) =>
        Transactions.Add(Transaction.Record(Person.Id, CharacterId, kind, cad, "CAD", 1m, at));

    public OutboundMessage Message(string text, MessageKind kind = MessageKind.Reply, Platform platform = Platform.Fanvue) =>
        new(CharacterId, Fan.Id, platform, kind, text, []);

    public MessageContext MessageContext(Fan? fan = null, int repliesToday = 0, int repliesLastTen = 0, bool active = true) =>
        new(Person, fan ?? Fan, active, KillSwitch, repliesToday, repliesLastTen, "UTC");

    public SalesOffer Offer(decimal price, OfferKind kind = OfferKind.PayPerViewMessage, string text = "New set from Sunday's hike is up if you want it.", Platform platform = Platform.Fanvue, Guid? referred = null) =>
        new(CharacterId, Fan.Id, platform, kind, price, text, referred);

    public OfferContext OfferContext(
        int offersToday = 0,
        int messagesSinceLastOffer = 50,
        DateTimeOffset? lastWinBack = null,
        Detection.InboundAssessment? lastInbound = null,
        bool referredActive = true,
        Fan? fan = null) =>
        new(Person, fan ?? Fan, true, KillSwitch, Transactions, offersToday, messagesSinceLastOffer, lastWinBack, lastInbound, referredActive);

    public static IEnumerable<string> Codes<T>(PolicyDecision<T> decision)
        where T : notnull => decision.Violations.Select(v => v.Code);
}
