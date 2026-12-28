#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Npgsql;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Approved_overdelivery_can_be_invoiced()
    {
        await using var f = await Fixture.Create();
        await f.SeedParties();

        var varianceAccount = Id();

        await f.Run(
            "INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'purchase-variance',true,'expense')",
            ("id", varianceAccount));

        var policy = Id();

        await f.Tx("erp", (w,t) =>
            f.Service.SaveProcurementPolicyAsync(w,
                new(policy, policy, null, f.Supplier,
                    10000, 500, 500, "Tolerance",
                    100, true, "Regression policy"), t),
            "approve_finance", f.ManagerSession);

        var pr = Id();
        var po = Id();
        var rr = Id();

        await f.Tx("erp", (w,t) =>
            f.Service.CreateRequestAsync(w,
                new(Id(), pr, f.Supplier, f.Key,
                    10000m, 120000), t),
            "purchase_request");

        await f.Tx("erp", (w,t) =>
            f.Service.ApproveRequestAsync(w,
                new(Id(), pr, 0), t),
            "approve_purchase", f.ManagerSession);

        await f.Tx("erp", (w,t) =>
            f.Service.CreateOrderAsync(w,
                new(Id(), po, pr, 1, 100000), t),
            "purchase_order");

        var approval = Id();

        await f.Tx("erp", (w,t) =>
            f.Service.ApproveReceivingVarianceAsync(w,
                new(approval, approval, po, rr,
                    12000m, 120000, f.Actor,
                    "Approved excess delivery"), t),
            "approve_purchase", f.ManagerSession);

        await f.Tx("erp", (w,t) =>
            f.Service.ReceiveOrderWithVarianceAsync(w,
                new(Id(), po, rr, 12000m,
                    120000, 0, 0, Day, approval), t),
            "purchase_receive");

        Assert.Equal(12000m, await f.Scalar<decimal>(
            "SELECT received_qty FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po", ("po",po)));
        Assert.Equal(120000L, await f.Scalar<long>(
            "SELECT received_centavos FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po", ("po",po)));
        Assert.Equal(1L, await f.Scalar<long>(
            "SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b AND receipt_id=@rr AND quantity=12000 AND cost_centavos=120000", ("rr",rr)));
        var replenishment = await f.Tx("erp", (w,t) =>
            f.Service.ReplenishmentAsync(w,50,0,t), "stock_read");
        Assert.Equal(0m, Assert.Single(replenishment, r => r.ItemId==f.Key.ItemId && r.LocationId==f.Key.LocationId).OutstandingOrderQuantity);
        await Assert.ThrowsAsync<PostgresException>(() => f.Run("""
            INSERT INTO erp_receiving_report(branch_id,receipt_id,order_id,supplier_id,quantity,cost_centavos,movement_id,source_id,actor,business_date)
            SELECT branch_id,gen_random_uuid(),order_id,supplier_id,quantity,cost_centavos,movement_id,source_id,actor,business_date
            FROM erp_receiving_report WHERE branch_id=@b AND receipt_id=@rr
            """, ("rr",rr)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w,t) =>
            f.Service.ReceiveOrderWithVarianceAsync(w,
                new(Id(), po, Id(), 1m, 1, 0, 1, Day, null), t), "purchase_receive"));
        await Assert.ThrowsAsync<PostgresException>(() => f.Run(
            "UPDATE erp_receiving_report SET cost_centavos=1 WHERE branch_id=@b AND receipt_id=@rr", ("rr",rr)));

        var invoice = Id();
        var exception = Id();
        var selfApproval = Id();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Tx("erp", (w,t) =>
            f.Service.ApproveThreeWayExceptionAsync(w,
                new(selfApproval, selfApproval, invoice, rr, 122500, f.Manager,
                    "Self approval refused"), t), "approve_finance", f.ManagerSession));

        await f.Tx("erp", (w,t) =>
            f.Service.ApproveThreeWayExceptionAsync(w,
                new(exception, exception, invoice, rr,
                    122500, f.Actor,
                    "Approved freight variance"), t),
            "approve_finance", f.ManagerSession);

        var posted = await f.Tx("erp", (w,t) =>
            f.Service.MatchInvoiceThreeWayAsync(w,
                new(Id(), invoice, rr, f.Supplier,
                    "REGRESSION-INV-01", 122500, Day,
                    varianceAccount, exception,
                    "Approved invoice variance"), t),
            "ap_invoice");

        Assert.NotNull(posted.JournalId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w,t) =>
            f.Service.MatchInvoiceThreeWayAsync(w,
                new(Id(), Id(), rr, f.Supplier, "REGRESSION-DUPLICATE", 120000, Day,
                    null, null, "Duplicate disposition refused"), t), "ap_invoice"));
        await Assert.ThrowsAsync<PostgresException>(() => f.Run("""
            INSERT INTO erp_supplier_return(branch_id,return_id,receipt_id,source_id,quantity,cost_centavos,movement_id,journal_id,approval_id,actor,business_date)
            SELECT branch_id,gen_random_uuid(),receipt_id,gen_random_uuid(),quantity,cost_centavos,gen_random_uuid(),NULL,NULL,actor,business_date
            FROM erp_receiving_report WHERE branch_id=@b AND receipt_id=@rr
            """, ("rr",rr)));

        Assert.Equal(122500L, await f.Scalar<long>(
            "SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@doc",
            ("doc", invoice)));

        Assert.Equal(10000m, await f.Scalar<decimal>(
            "SELECT ordered_qty FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po",
            ("po", po)));

        Assert.Equal(100000L, await f.Scalar<long>(
            "SELECT total_centavos FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po",
            ("po", po)));
    }
}
#endif
