using System;
using System.Collections.Immutable;
using System.Linq;

namespace Cafe.Api.Modules.Sales.Domain;

public enum SaleState { Draft, Held, Confirmed, Preparing, Ready, Fulfilled, Voided }
public enum TenderKind { Cash, ManualElectronic }
public enum TenderState { Pending, Confirmed, Rejected }
public sealed record BillLine(Guid VariantId, string Description, int Quantity, long UnitCentavos);
public sealed record BillSnapshot
{
    private BillSnapshot() { }
    public Guid CatalogRevision { get; private init; }
    public Guid? DeliveryRevision { get; private init; }
    public ImmutableArray<BillLine> Lines { get; private init; }
    public long DeliveryCentavos { get; private init; }
    public long DiscountCentavos { get; private init; }
    public long TotalCentavos { get; private init; }

    // Caller must construct lines, discounts and delivery fee from authoritative versioned server data.
    public static BillSnapshot Freeze(Guid catalogRevision, ImmutableArray<BillLine> lines, Guid? deliveryRevision,
        long deliveryCentavos, long discountCentavos)
    {
        Guard.Id(catalogRevision);
        if (lines.IsDefaultOrEmpty || deliveryCentavos < 0 || discountCentavos < 0 ||
            (deliveryRevision is null && deliveryCentavos != 0) || deliveryRevision == Guid.Empty)
            throw new ArgumentException("Invalid bill snapshot.");
        long subtotal = 0;
        foreach (var line in lines)
        {
            Guard.Id(line.VariantId); Guard.Reason(line.Description);
            if (line.Quantity <= 0 || line.UnitCentavos < 0) throw new ArgumentException("Invalid line.");
            subtotal = checked(subtotal + checked(line.UnitCentavos * line.Quantity));
        }
        var total = checked(subtotal + deliveryCentavos - discountCentavos);
        if (total <= 0) throw new SalesConflict("Zero/negative sale requires separate qualified policy.");
        return new() { CatalogRevision = catalogRevision, Lines = lines, DeliveryRevision = deliveryRevision,
            DeliveryCentavos = deliveryCentavos, DiscountCentavos = discountCentavos, TotalCentavos = total };
    }
}
public sealed record Tender(Guid Id, TenderKind Kind, TenderState State, long AppliedCentavos, long ReceivedCentavos,
    string? EvidenceReference, Guid ActorId, Guid? ConfirmedBy)
{
    public long ChangeCentavos => Kind == TenderKind.Cash ? checked(ReceivedCentavos - AppliedCentavos) : 0;
}
public sealed record Reversal(Guid Id, Guid TenderId, long Centavos, Guid RequestedBy, Guid ApprovedBy, string Reason, string? EvidenceReference);
public sealed record SaleCashResult(Sale Order, CashierShift Shift);

// Pure transition model. Persist order, shift, ERP effects, audit and outbox atomically.
// The ticket ID denotes an intent, not proof of delivery to a kitchen.
public sealed record Sale
{
    private Sale() { }
    public Guid Id { get; private init; }
    public Guid BranchId { get; private init; }
    public Guid ShiftId { get; private init; }
    public Guid CashierId { get; private init; }
    public long Version { get; private init; }
    public SaleState State { get; private init; }
    public BillSnapshot? Bill { get; private init; }
    public ImmutableArray<Tender> Tenders { get; private init; } = [];
    public ImmutableArray<Reversal> Reversals { get; private init; } = [];
    public Guid? KitchenTicketId { get; private init; }
    public bool KitchenDeliveryProved { get; private init; }
    public long ConfirmedCentavos => Tenders.Where(t => t.State == TenderState.Confirmed).Sum(t => t.AppliedCentavos);
    public long PendingCentavos => Tenders.Where(t => t.State == TenderState.Pending).Sum(t => t.AppliedCentavos);
    public long RefundedCentavos => Reversals.Sum(r => r.Centavos);
    public bool FullyPaid => Bill is not null && ConfirmedCentavos - RefundedCentavos == Bill.TotalCentavos;
    public long UnallocatedCentavos => checked((Bill?.TotalCentavos ?? 0) - ConfirmedCentavos - PendingCentavos);

    public static Sale Create(Guid id, CashierShift shift, SalesActor actor, long shiftVersion)
    {
        Guard.Id(id); shift.RequireCustody(actor, shiftVersion);
        return new() { Id = id, BranchId = shift.BranchId, ShiftId = shift.Id, CashierId = actor.ActorId, Version = 1, State = SaleState.Draft };
    }
    private void Scope(SalesActor actor, long version) { Guard.Scope(actor, BranchId); Guard.Version(Version, version); }
    private void Cashier(SalesActor actor, long version)
    {
        Scope(actor, version);
        if (actor.ActorId != CashierId) throw new SalesConflict("Named order cashier required.");
    }
    private long Next => checked(Version + 1);
    public Sale Hold(SalesActor actor, long version)
    {
        Cashier(actor, version);
        if (State != SaleState.Draft) throw new SalesConflict("Only draft orders may be held.");
        return this with { State = SaleState.Held, Version = Next };
    }
    public Sale Resume(SalesActor actor, long version)
    {
        Cashier(actor, version);
        if (State != SaleState.Held) throw new SalesConflict("Held order required.");
        return this with { State = SaleState.Draft, Version = Next };
    }
    // Reserve frozen BOM demand in the same authoritative transaction or roll back this transition.
    public Sale Confirm(SalesActor actor, long version, CashierShift shift, long shiftVersion, BillSnapshot bill)
    {
        Cashier(actor, version); RequireOriginalShift(shift, actor, shiftVersion);
        if (State != SaleState.Draft || bill is null) throw new SalesConflict("Draft and frozen bill required.");
        return this with { Bill = bill, State = SaleState.Confirmed, Version = Next };
    }
    private void RequireOriginalShift(CashierShift shift, SalesActor actor, long shiftVersion)
    {
        shift.RequireCustody(actor, shiftVersion);
        if (shift.Id != ShiftId || shift.BranchId != BranchId) throw new SalesConflict("Order custody mismatch.");
    }
    private void RequireTender(Guid id)
    {
        Guard.Id(id);
        if (State != SaleState.Confirmed || Bill is null || Tenders.Any(t => t.Id == id))
            throw new SalesConflict("Confirmed order and unused tender ID required.");
    }
    private Sale WithTender(Tender tender)
    {
        var result = this with { Tenders = Tenders.Add(tender), Version = Next };
        return result.FullyPaid ? result with { KitchenTicketId = Id } : result;
    }

    public SaleCashResult PayCash(SalesActor actor, long version, CashierShift shift, long shiftVersion, Guid tenderId, long received)
    {
        Cashier(actor, version); RequireOriginalShift(shift, actor, shiftVersion); RequireTender(tenderId); Guard.Positive(received);
        if (UnallocatedCentavos <= 0) throw new SalesConflict("No unallocated bill balance.");
        // Do not return change against an amount reserved by unresolved evidence.
        if (PendingCentavos > 0 && received > UnallocatedCentavos) throw new SalesConflict("Resolve pending evidence before change.");
        var applied = Math.Min(received, UnallocatedCentavos);
        var nextShift = shift.Append(actor, shiftVersion, tenderId, CashKind.Sale, applied, "Cash tender net of change");
        return new(WithTender(new(tenderId, TenderKind.Cash, TenderState.Confirmed, applied, received, null, actor.ActorId, actor.ActorId)), nextShift);
    }

    public Sale SubmitEvidence(SalesActor actor, long version, CashierShift shift, long shiftVersion,
        Guid tenderId, long amount, string reference)
    {
        Cashier(actor, version); RequireOriginalShift(shift, actor, shiftVersion); RequireTender(tenderId);
        Guard.Positive(amount); Guard.Reason(reference);
        if (amount > UnallocatedCentavos || Tenders.Any(t => t.EvidenceReference == reference))
            throw new SalesConflict("Evidence exceeds balance or reference already exists.");
        // Branch-wide evidence-reference uniqueness belongs to persistence.
        return WithTender(new(tenderId, TenderKind.ManualElectronic, TenderState.Pending, amount, amount, reference, actor.ActorId, null));
    }
    // Caller must authorize manual evidence reconciliation; this is not provider settlement.
    public Sale ResolveEvidence(SalesActor actor, long version, CashierShift shift, Guid tenderId, bool confirmed)
    {
        Scope(actor, version);
        if (State != SaleState.Confirmed || shift.Id != ShiftId || shift.BranchId != BranchId || shift.State != ShiftState.Open)
            throw new SalesConflict("Open original shift and confirmed order required.");
        var index = -1;
        for (var i = 0; i < Tenders.Length; i++) if (Tenders[i].Id == tenderId) { index = i; break; }
        if (index < 0 || Tenders[index].State != TenderState.Pending || actor.ActorId == Tenders[index].ActorId)
            throw new SalesConflict("Pending evidence and independent reconciler required.");
        var t = Tenders[index] with { State = confirmed ? TenderState.Confirmed : TenderState.Rejected, ConfirmedBy = actor.ActorId };
        var result = this with { Tenders = Tenders.SetItem(index, t), Version = Next };
        return result.FullyPaid ? result with { KitchenTicketId = Id } : result;
    }

    // Requires trusted durable kitchen delivery proof, not a client success flag.
    public Sale AcknowledgeKitchen(SalesActor actor, long version, Guid ticketId)
    {
        Scope(actor, version);
        if (State != SaleState.Confirmed || !FullyPaid || KitchenTicketId != ticketId || KitchenDeliveryProved)
            throw new SalesConflict("Unacknowledged paid ticket required.");
        return this with { KitchenDeliveryProved = true, Version = Next };
    }
    // Consume frozen reservation once in same transaction as preparation.
    public Sale StartPreparation(SalesActor actor, long version)
    {
        Scope(actor, version);
        if (State != SaleState.Confirmed || !FullyPaid || !KitchenDeliveryProved)
            throw new SalesConflict("Fully confirmed payment and proven kitchen delivery required.");
        return this with { State = SaleState.Preparing, Version = Next };
    }
    public Sale MarkReady(SalesActor actor, long version)
    {
        Scope(actor, version);
        if (State != SaleState.Preparing) throw new SalesConflict("Preparing order required.");
        return this with { State = SaleState.Ready, Version = Next };
    }
    public Sale Fulfill(SalesActor actor, long version)
    {
        Scope(actor, version);
        if (State != SaleState.Ready) throw new SalesConflict("Ready order required.");
        return this with { State = SaleState.Fulfilled, Version = Next };
    }
    // Manager authorization is a separate server grant; no client-supplied approval flags.
    private void IndependentApproval(SalesActor cashier, SalesActor manager, long version, string reason)
    {
        Scope(cashier, version); Guard.Scope(manager, BranchId); Guard.Reason(reason);
        if (cashier.ActorId == manager.ActorId || manager.ActorId == CashierId)
            throw new SalesConflict("Independent manager approval required.");
    }

    // First slice supports void of unpaid/preparation-not-started cash-only orders.
    // Electronic/mixed void is refused until evidence-linked reversal is qualified.
    // Caller releases reservation, reverses financial postings, cancels ticket atomically.
    public SaleCashResult Void(SalesActor cashier, SalesActor manager, long version, CashierShift shift, long shiftVersion,
        Guid reversalId, string reason)
    {
        IndependentApproval(cashier, manager, version, reason); shift.RequireCustody(cashier, shiftVersion); Guard.Id(reversalId);
        if (shift.BranchId != BranchId || State is not (SaleState.Draft or SaleState.Held or SaleState.Confirmed) ||
            PendingCentavos != 0 || Tenders.Any(t => t.State == TenderState.Confirmed && t.Kind != TenderKind.Cash))
            throw new SalesConflict("Unsupported void state or tender.");
        var cash = ConfirmedCentavos;
        var nextShift = cash == 0 ? shift : shift.Append(cashier, shiftVersion, reversalId, CashKind.Refund, cash, reason);
        // A void groups all original cash tenders under one source. Individual tender lineage is retained.
        var reversals = Reversals.AddRange(Tenders.Where(t => t.State == TenderState.Confirmed)
            .Select(t => new Reversal(reversalId, t.Id, t.AppliedCentavos, cashier.ActorId, manager.ActorId, reason, null)));
        return new(this with { State = SaleState.Voided, Reversals = reversals, Version = Next }, nextShift);
    }

    // Cash refunds after fulfillment do not implicitly restore inventory. ERP requires explicit return/waste decision.
    public SaleCashResult RefundCash(SalesActor cashier, SalesActor manager, long version, CashierShift shift, long shiftVersion,
        Guid reversalId, Guid tenderId, long amount, string reason)
    {
        IndependentApproval(cashier, manager, version, reason); shift.RequireCustody(cashier, shiftVersion); Guard.Id(reversalId); Guard.Positive(amount);
        if (shift.BranchId != BranchId || State != SaleState.Fulfilled || Reversals.Any(r => r.Id == reversalId))
            throw new SalesConflict("Fulfilled order and unused refund source required.");
        var tender = Tenders.SingleOrDefault(t => t.Id == tenderId && t.Kind == TenderKind.Cash && t.State == TenderState.Confirmed);
        if (tender is null || amount > checked(tender.AppliedCentavos - Reversals.Where(r => r.TenderId == tenderId).Sum(r => r.Centavos)))
            throw new SalesConflict("Refund exceeds original confirmed cash tender.");
        var nextShift = shift.Append(cashier, shiftVersion, reversalId, CashKind.Refund, amount, reason);
        return new(this with { Reversals = Reversals.Add(new(reversalId, tenderId, amount, cashier.ActorId, manager.ActorId, reason, null)), Version = Next }, nextShift);
    }
}
