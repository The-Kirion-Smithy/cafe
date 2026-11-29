using Cafe.Api.Modules.Sales.Domain;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed class LifecycleTests
{
    private readonly Guid branch = Guid.NewGuid();
    private readonly Guid drawer = Guid.NewGuid();
    private readonly Guid terminal = Guid.NewGuid();
    private SalesActor Cashier { get; }
    private SalesActor Manager { get; }
    private SalesActor Kitchen { get; }
    public LifecycleTests()
    {
        Cashier = new(Guid.NewGuid(), branch);
        Manager = new(Guid.NewGuid(), branch);
        Kitchen = new(Guid.NewGuid(), branch);
    }
    private CashierShift Open(long opening = 10000) => CashierShift.Open(Guid.NewGuid(), drawer, terminal, Cashier, new DateOnly(2026,11,30), opening);
    private BillSnapshot Bill(long amount = 10000) => BillSnapshot.Freeze(Guid.NewGuid(), [new(Guid.NewGuid(), "Coffee", 1, amount)], null, 0, 0);
    private Sale Confirm(CashierShift shift, long total = 10000)
    {
        var sale = Sale.Create(Guid.NewGuid(), shift, Cashier, shift.Version);
        return sale.Confirm(Cashier, sale.Version, shift, shift.Version, Bill(total));
    }
    private Sale Fulfill(Sale sale)
    {
        sale = sale.AcknowledgeKitchen(Kitchen, sale.Version, sale.Id);
        sale = sale.StartPreparation(Kitchen, sale.Version);
        sale = sale.MarkReady(Kitchen, sale.Version);
        return sale.Fulfill(Kitchen, sale.Version);
    }

    [Fact] public void CashSaleChangeFulfillmentAndBlindCloseReconcile()
    {
        var shift = Open(); var order = Confirm(shift);
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 12000);
        Assert.Equal(2000L, paid.Order.Tenders[0].ChangeCentavos);
        Assert.Equal(20000L, paid.Shift.ExpectedCentavos);
        Assert.Equal(10000L, shift.ExpectedCentavos);
        Assert.Equal(order.Id, paid.Order.KitchenTicketId);
        Assert.False(paid.Order.KitchenDeliveryProved);
        var fulfilled = Fulfill(paid.Order);
        Assert.Equal(SaleState.Fulfilled, fulfilled.State);
        var counted = paid.Shift.SubmitBlindCount(Cashier, paid.Shift.Version, 20000, true);
        var closed = counted.Seal(Cashier, counted.Version, false, true, "");
        Assert.Equal(ShiftState.Closed, closed.State);
        Assert.Equal(0L, closed.Closure!.VarianceCentavos);
        Assert.Throws<SalesConflict>(() => closed.RecordManual(Cashier, closed.Version, Guid.NewGuid(), CashKind.CashIn, 1, "Late"));
    }

    [Fact] public void MixedTenderRequiresEvidenceConfirmationAndKitchenProof()
    {
        var shift = Open(); var order = Confirm(shift);
        var electronic = Guid.NewGuid();
        order = order.SubmitEvidence(Cashier, order.Version, shift, shift.Version, electronic, 6000, "manual-test-ref");
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 4000);
        Assert.False(paid.Order.FullyPaid);
        Assert.Null(paid.Order.KitchenTicketId);
        Assert.Equal(14000L, paid.Shift.ExpectedCentavos);
        Assert.Throws<SalesConflict>(() => paid.Order.StartPreparation(Kitchen, paid.Order.Version));
        Assert.Throws<SalesConflict>(() => paid.Order.ResolveEvidence(Cashier, paid.Order.Version, paid.Shift, electronic, true));
        var confirmed = paid.Order.ResolveEvidence(Manager, paid.Order.Version, paid.Shift, electronic, true);
        Assert.True(confirmed.FullyPaid);
        Assert.Equal(confirmed.Id, confirmed.KitchenTicketId);
        Assert.Throws<SalesConflict>(() => confirmed.StartPreparation(Kitchen, confirmed.Version));
        Assert.Equal(SaleState.Fulfilled, Fulfill(confirmed).State);
    }

    [Fact] public void StaleAndDuplicateTenderCannotApplyToCurrentState()
    {
        var shift = Open(); var order = Confirm(shift); var id = Guid.NewGuid();
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, id, 1000);
        Assert.Throws<SalesConflict>(() => paid.Order.PayCash(Cashier, order.Version, paid.Shift, paid.Shift.Version, id, 1000));
        Assert.Throws<SalesConflict>(() => paid.Order.PayCash(Cashier, paid.Order.Version, paid.Shift, paid.Shift.Version, id, 1000));
        Assert.Equal(1000L, paid.Order.ConfirmedCentavos);
        Assert.Single(paid.Shift.Movements);
    }

    [Fact] public void CrossBranchWrongCashierAndClosedShiftRefused()
    {
        var shift = Open(); var order = Confirm(shift);
        Assert.Throws<SalesConflict>(() => order.PayCash(new(Guid.NewGuid(), Guid.NewGuid()), order.Version, shift, shift.Version, Guid.NewGuid(), 1000));
        Assert.Throws<SalesConflict>(() => order.PayCash(Manager, order.Version, shift, shift.Version, Guid.NewGuid(), 1000));
        var counted = shift.SubmitBlindCount(Cashier, shift.Version, shift.ExpectedCentavos, true);
        Assert.Throws<SalesConflict>(() => order.PayCash(Cashier, order.Version, counted, counted.Version, Guid.NewGuid(), 1000));
    }

    [Fact] public void BlindVarianceNeedsIndependentSupervisorAndReconciliation()
    {
        var shift = Open();
        shift = shift.RecordManual(Cashier, shift.Version, Guid.NewGuid(), CashKind.CashIn, 500, "Float");
        shift = shift.RecordManual(Cashier, shift.Version, Guid.NewGuid(), CashKind.PaidOut, 200, "Expense");
        shift = shift.RecordManual(Cashier, shift.Version, Guid.NewGuid(), CashKind.Drop, 300, "Deposit");
        Assert.Equal(10000L, shift.ExpectedCentavos);
        var counted = shift.SubmitBlindCount(Cashier, shift.Version, 9900, true);
        Assert.Throws<SalesConflict>(() => counted.Seal(Cashier, counted.Version, true, true, "Short"));
        Assert.Throws<SalesConflict>(() => counted.Seal(Manager, counted.Version, true, false, "Short"));
        Assert.Throws<SalesConflict>(() => counted.Seal(Manager, counted.Version, false, true, "Short"));
        var closed = counted.Seal(Manager, counted.Version, true, true, "Count verified");
        Assert.Equal(-100L, closed.Closure!.VarianceCentavos);
    }

    [Fact] public void HeldDraftAndFrozenDeliveryBill()
    {
        var shift = Open(); var order = Sale.Create(Guid.NewGuid(), shift, Cashier, shift.Version);
        var held = order.Hold(Cashier, order.Version);
        Assert.Throws<SalesConflict>(() => held.Confirm(Cashier, held.Version, shift, shift.Version, Bill()));
        var resumed = held.Resume(Cashier, held.Version);
        var revision = Guid.NewGuid();
        var bill = BillSnapshot.Freeze(Guid.NewGuid(), [new(Guid.NewGuid(), "Coffee", 2, 4000)], revision, 1500, 500);
        order = resumed.Confirm(Cashier, resumed.Version, shift, shift.Version, bill);
        Assert.Equal(9000L, order.Bill!.TotalCentavos);
        Assert.Equal(revision, order.Bill.DeliveryRevision);
        Assert.Throws<SalesConflict>(() => order.Confirm(Cashier, order.Version, shift, shift.Version, Bill()));
        Assert.Throws<ArgumentException>(() => BillSnapshot.Freeze(Guid.NewGuid(), bill.Lines, null, 1500, 0));
    }

    [Fact] public void CashVoidRequiresIndependentManagerAndReversesExactNet()
    {
        var shift = Open(); var order = Confirm(shift);
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 12000);
        Assert.Throws<SalesConflict>(() => paid.Order.Void(Cashier, Cashier, paid.Order.Version, paid.Shift, paid.Shift.Version, Guid.NewGuid(), "Void"));
        var result = paid.Order.Void(Cashier, Manager, paid.Order.Version, paid.Shift, paid.Shift.Version, Guid.NewGuid(), "Void");
        Assert.Equal(SaleState.Voided, result.Order.State);
        Assert.Equal(10000L, result.Shift.ExpectedCentavos);
        Assert.Equal(10000L, result.Order.RefundedCentavos);
        Assert.Throws<SalesConflict>(() => result.Order.AcknowledgeKitchen(Kitchen, result.Order.Version, result.Order.Id));
    }

    [Fact] public void PostFulfillmentRefundDisabledUntilReversalBudgetQualifies()
    {
        var shift = Open(); var order = Confirm(shift); var tender = Guid.NewGuid();
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, tender, 10000);
        var fulfilled = Fulfill(paid.Order);
        Assert.Throws<SalesConflict>(() => fulfilled.RefundCash(Cashier, Manager, fulfilled.Version, paid.Shift, paid.Shift.Version, Guid.NewGuid(), tender, 4000, "Return"));
        Assert.Equal(20000L, paid.Shift.ExpectedCentavos);
        Assert.Throws<SalesConflict>(() => fulfilled.Void(Cashier, Manager, fulfilled.Version, paid.Shift, paid.Shift.Version, Guid.NewGuid(), "Too late"));
    }

    [Fact] public void WrongDrawerCannotVoidOriginalSale()
    {
        var shift = Open(); var order = Confirm(shift);
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 10000);
        var other = CashierShift.Open(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Cashier, shift.BusinessDate, 20000);
        Assert.Throws<SalesConflict>(() => paid.Order.Void(Cashier, Manager, paid.Order.Version, other, other.Version, Guid.NewGuid(), "Wrong drawer"));
        Assert.Empty(other.Movements);
    }

    [Fact] public void UnresolvedObligationsDoNotEnterCountedState()
    {
        var shift = Open(); var order = Confirm(shift);
        var pending = order.SubmitEvidence(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 10000, "pending");
        Assert.Throws<SalesConflict>(() => shift.SubmitBlindCount(Cashier, shift.Version, 10000, false));
        Assert.Equal(ShiftState.Open, shift.State);
        var resolved = pending.ResolveEvidence(Manager, pending.Version, shift, pending.Tenders[0].Id, false);
        Assert.Equal(10000L, resolved.UnallocatedCentavos);
    }

    [Fact] public void UnpaidOrUnacknowledgedAndDuplicateKitchenActionsRefused()
    {
        var shift = Open(); var order = Confirm(shift);
        Assert.Throws<SalesConflict>(() => order.AcknowledgeKitchen(Kitchen, order.Version, order.Id));
        var paid = order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 10000);
        Assert.Throws<SalesConflict>(() => paid.Order.AcknowledgeKitchen(Kitchen, paid.Order.Version, Guid.NewGuid()));
        var ack = paid.Order.AcknowledgeKitchen(Kitchen, paid.Order.Version, paid.Order.Id);
        Assert.Throws<SalesConflict>(() => ack.AcknowledgeKitchen(Kitchen, ack.Version, ack.Id));
        var prep = ack.StartPreparation(Kitchen, ack.Version);
        Assert.Throws<SalesConflict>(() => prep.StartPreparation(Kitchen, prep.Version));
    }

    [Fact] public void PendingEvidenceCannotCauseOvercollectionOrCashChange()
    {
        var shift = Open(); var order = Confirm(shift); var evidence = Guid.NewGuid();
        order = order.SubmitEvidence(Cashier, order.Version, shift, shift.Version, evidence, 8000, "reference");
        Assert.Throws<SalesConflict>(() => order.SubmitEvidence(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 2001, "another"));
        Assert.Throws<SalesConflict>(() => order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 2001));
        order = order.ResolveEvidence(Manager, order.Version, shift, evidence, false);
        Assert.Equal(10000L, order.UnallocatedCentavos);
        Assert.True(order.PayCash(Cashier, order.Version, shift, shift.Version, Guid.NewGuid(), 10000).Order.FullyPaid);
    }

    [Fact] public void ManualMovementsCannotDuplicateOrOverdraw()
    {
        var shift = Open(); var id = Guid.NewGuid();
        shift = shift.RecordManual(Cashier, shift.Version, id, CashKind.Drop, 5000, "Drop");
        Assert.Throws<SalesConflict>(() => shift.RecordManual(Cashier, shift.Version, id, CashKind.Drop, 5000, "Duplicate"));
        Assert.Throws<SalesConflict>(() => shift.RecordManual(Cashier, shift.Version, Guid.NewGuid(), CashKind.PaidOut, 5001, "Overdraw"));
        Assert.Throws<SalesConflict>(() => shift.RecordManual(Cashier, shift.Version, Guid.NewGuid(), CashKind.Sale, 1000, "Forged sale"));
    }
}
