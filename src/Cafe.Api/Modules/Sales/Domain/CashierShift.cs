using System;
using System.Collections.Immutable;
using System.Linq;

namespace Cafe.Api.Modules.Sales.Domain;

// Only a server adapter may construct these facts after platform authorization.
// Domain scope checks are defense in depth, not IAM or an API authorization mechanism.
public sealed record SalesActor(Guid ActorId, Guid BranchId);
public sealed class SalesConflict(string message) : InvalidOperationException(message);
public enum ShiftState { Open, Counted, Closed }
public enum CashKind { Sale, Refund, Collection, CashIn, CashOut, PaidOut, Drop }
public sealed record CashMovement(Guid SourceId, CashKind Kind, long Centavos, Guid ActorId, string Reason);
public sealed record CountReceipt(long ActualCentavos, Guid CountedBy);
public sealed record CloseReceipt(long ExpectedCentavos, long ActualCentavos, Guid ClosedBy, string Reason)
{
    public long VarianceCentavos => checked(ActualCentavos - ExpectedCentavos);
}
public sealed record CashierShift
{
    private CashierShift() { }
    public Guid Id { get; private init; }
    public Guid BranchId { get; private init; }
    public Guid DrawerId { get; private init; }
    public Guid TerminalId { get; private init; }
    public Guid CashierId { get; private init; }
    public DateOnly BusinessDate { get; private init; }
    public long OpeningCentavos { get; private init; }
    public long Version { get; private init; }
    public ShiftState State { get; private init; }
    public ImmutableArray<CashMovement> Movements { get; private init; } = [];
    public CountReceipt? Count { get; private init; }
    public CloseReceipt? Closure { get; private init; }
    // Never serialize this aggregate to a cashier before the blind count.
    public long ExpectedCentavos => Movements.Aggregate(OpeningCentavos, (balance, m) =>
        checked(balance + (m.Kind is CashKind.Sale or CashKind.Collection or CashKind.CashIn ? m.Centavos : -m.Centavos)));

    public static CashierShift Open(Guid id, Guid drawer, Guid terminal, SalesActor actor, DateOnly day, long opening)
    {
        Guard.Id(id); Guard.Id(drawer); Guard.Id(terminal); Guard.Actor(actor);
        if (opening < 0 || day == default) throw new ArgumentOutOfRangeException(nameof(opening));
        // DB must enforce one active drawer and configured cashier/device custody.
        return new() { Id = id, BranchId = actor.BranchId, DrawerId = drawer, TerminalId = terminal,
            CashierId = actor.ActorId, BusinessDate = day, OpeningCentavos = opening, State = ShiftState.Open, Version = 1 };
    }

    internal void RequireCustody(SalesActor actor, long version)
    {
        Guard.Scope(actor, BranchId); Guard.Version(Version, version);
        if (actor.ActorId != CashierId || State != ShiftState.Open)
            throw new SalesConflict("Open named cashier custody required.");
    }

    public CashierShift RecordManual(SalesActor actor, long version, Guid sourceId, CashKind kind, long amount, string reason)
    {
        if (kind is not (CashKind.CashIn or CashKind.CashOut or CashKind.PaidOut or CashKind.Drop))
            throw new SalesConflict("Sale, collection and refund cash must originate from authorized source workflows.");
        return Append(actor, version, sourceId, kind, amount, reason);
    }

    internal CashierShift Append(SalesActor actor, long version, Guid sourceId, CashKind kind, long amount, string reason)
    {
        RequireCustody(actor, version); Guard.Id(sourceId); Guard.Positive(amount); Guard.Reason(reason);
        if (Movements.Any(m => m.SourceId == sourceId)) throw new SalesConflict("Duplicate cash source.");
        var result = this with { Movements = Movements.Add(new(sourceId, kind, amount, actor.ActorId, reason)), Version = checked(Version + 1) };
        if (result.ExpectedCentavos < 0) throw new SalesConflict("Insufficient drawer cash.");
        return result;
    }

    public CashierShift SubmitBlindCount(SalesActor actor, long version, long actual, bool obligationsResolved)
    {
        RequireCustody(actor, version);
        if (!obligationsResolved) throw new SalesConflict("Unresolved shift obligations.");
        if (actual < 0) throw new ArgumentOutOfRangeException(nameof(actual));
        return this with { Count = new(actual, actor.ActorId), State = ShiftState.Counted, Version = checked(Version + 1) };
    }

    // Caller must independently prove pending terminal events reconciled and close obligations resolved.
    // supervisorAuthorized must be a server-derived grant, never a client flag.
    public CashierShift Seal(SalesActor actor, long version, bool supervisorAuthorized, bool reconciliationComplete, string reason)
    {
        Guard.Scope(actor, BranchId); Guard.Version(Version, version);
        if (State != ShiftState.Counted || Count is null || !reconciliationComplete)
            throw new SalesConflict("Submitted count and completed reconciliation required.");
        var variance = checked(Count.ActualCentavos - ExpectedCentavos);
        if (variance != 0)
        {
            if (!supervisorAuthorized || actor.ActorId == CashierId || actor.ActorId == Count.CountedBy)
                throw new SalesConflict("Independent supervisor approval required for variance.");
            Guard.Reason(reason);
        }
        else if (actor.ActorId != CashierId && !supervisorAuthorized)
            throw new SalesConflict("Cashier or authorized supervisor required.");
        return this with { Closure = new(ExpectedCentavos, Count.ActualCentavos, actor.ActorId, reason),
            State = ShiftState.Closed, Version = checked(Version + 1) };
    }
}

internal static class Guard
{
    public static void Id(Guid id) { if (id == Guid.Empty) throw new ArgumentException("Nonempty ID required."); }
    public static void Actor(SalesActor actor) { Id(actor.ActorId); Id(actor.BranchId); }
    public static void Scope(SalesActor actor, Guid branch) { Actor(actor); if (actor.BranchId != branch) throw new SalesConflict("Branch mismatch."); }
    public static void Version(long current, long expected) { if (current != expected) throw new SalesConflict("Stale version."); }
    public static void Positive(long amount) { if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount)); }
    public static void Reason(string reason) { if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reason required."); }
}
