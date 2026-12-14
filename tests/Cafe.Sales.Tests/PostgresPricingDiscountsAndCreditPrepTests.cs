#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Credit_preparation_proposal_is_nonposting_and_only_latest_customer_binding_is_discoverable()
    {
        await using var f = await Fixture.Create(); await f.Open();
        var firstCustomer = Id(); var correctedCustomer = Id();
        await f.Sql("INSERT INTO erp_party(branch_id,party_id,name,supplier,customer,active) VALUES(@b,@first,'First Customer',false,true,true),(@b,@second,'Corrected Customer',false,true,true)",
            ("first", firstCustomer), ("second", correctedCustomer));
        var sale = Id();
        await f.Call("confirm", (s, a) => s.ConfirmAsync(a, Request(), new(f.At(1), sale, f.Variant, f.Revision, 1)));
        var initial = Id();
        await f.Call("confirm-cart", (s, a) => s.ProposeCreditPreparationAsync(a, new(initial, "initial-proposal"),
            new(initial, initial, f.At(1), sale, 1, firstCustomer, null, "Initial customer selection")));
        var rejected = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ProposeCreditPreparationAsync(a, new(rejected, "wrong-prior"),
            new(rejected, rejected, f.At(1), sale, 1, correctedCustomer, null, "Incorrect predecessor"))));
        var corrected = Id();
        await f.Call("confirm-cart", (s, a) => s.ProposeCreditPreparationAsync(a, new(corrected, "corrected-proposal"),
            new(corrected, corrected, f.At(1), sale, 1, correctedCustomer, initial, "Corrected customer before approval")));
        var visible = await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.CreditPrepProposalsAsync(w, t), f.Manager);
        var latest = Assert.Single(visible);
        Assert.Equal(corrected, latest.ProposalId);
        Assert.Equal(correctedCustomer, latest.CustomerId);
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM erp_open_document WHERE branch_id=@b"));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='ar_invoice'"));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM sales_tender WHERE branch_id=@b AND sale_id=@sale", ("sale", sale)));
    }

    [Fact]
    public async Task Scheduled_channel_pricing_and_governed_discounts_enforce_priority_compatibility_caps_and_approvals()
    {
        await using var f = await Fixture.Create(); await f.Open();
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@id,@mgr,@b,'erp','catalog_write')", ("id", Id()), ("mgr", f.Manager));
        var today = await f.Scalar<DateOnly>("SELECT business_date FROM sales_shift WHERE branch_id=@b AND shift_id=@sh", ("sh", f.ShiftId));
        async Task<MutationOutcome> PubPrice(PublishPriceSchedule cmd)
        {
            await using var db = new Cafe.Api.Persistence.CafeDbContext(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Cafe.Api.Persistence.CafeDbContext>().UseNpgsql(f.ConnectionString).Options);
            var access = new BranchAccess(db);
            var scope = await access.RequireAsync(f.ManagerSessionId, f.Branch, "erp", "catalog_write", default) ?? throw new UnauthorizedAccessException();
            var erp = new PostgresErpTransactions();
            return await new SalesTransactions(new PlatformTransactions(db, access), erp, access, erp).PublishPriceScheduleAsync(scope, new(cmd.SourceId, Id().ToString("N")), cmd);
        }

        // 1) R04-D17: Publish CompanyBase (15000), BranchOverride (16000), ChannelOverride for Delivery (18000)
        var pBase = Id(); var pBranch = Id(); var pDeliv = Id();
        await PubPrice(new(pBase, pBase, f.Variant, "CompanyBase", "ALL", 15000, today.AddDays(-5), null, true, "Base price"));
        await PubPrice(new(pBranch, pBranch, f.Variant, "BranchOverride", "ALL", 16000, today.AddDays(-2), null, true, "Branch override"));
        await PubPrice(new(pDeliv, pDeliv, f.Variant, "ChannelOverride", "Delivery", 18000, today, null, true, "Delivery markup"));

        // Confirm Counter order -> resolves BranchOverride 16000 x 2 = 32000; Delivery order -> resolves ChannelOverride 18000 x 1 = 18000
        var saleCounter = Id();
        var resCounter = await f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(saleCounter, Id().ToString("N")), new(f.At(1), saleCounter, new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter")));
        Assert.Equal(32000L, JsonDocument.Parse(resCounter.Json).RootElement.GetProperty("totalCentavos").GetInt64());
        var saleDeliv = Id();
        var resDeliv = await f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(saleDeliv, Id().ToString("N")), new(f.At(1), saleDeliv, new[] { new CartLine(f.Variant, f.Revision, 1) }, "Delivery")));
        Assert.Equal(18000L, JsonDocument.Parse(resDeliv.Json).RootElement.GetProperty("totalCentavos").GetInt64());

        // Later price increase does NOT alter historical order snapshot
        var pLater = Id();
        await PubPrice(new(pLater, pLater, f.Variant, "BranchOverride", "ALL", 20000, today, null, true, "New price"));
        Assert.Equal(32000L, await f.Scalar<long>("SELECT (bill_snapshot->>'total')::bigint FROM sales_order WHERE branch_id=@b AND sale_id=@id", ("id", saleCounter)));

        // 2) R04-D15/D16: Governance (max 30% = 3000 bps, max combined 10000, min selling price 10000, no default stacking, discretionary threshold 500)
        var govId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountGovernanceAsync(a, new(govId, Id().ToString("N")), new(govId, govId, null, 3000, 10000, 10000, false, 500, true, "Branch discount policy")), f.Manager);

        // Publish rules: Qty 10% (stackable, group PROMO, prio 1), Product 1000 fixed (stackable, group LOYALTY, prio 2), Non-stackable 15% (prio 1), Discretionary 2500 fixed (prio 3)
        var rQty = Id(); var rProd = Id(); var rNoStack = Id(); var rDisc = Id(); var rTooBig = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountRuleAsync(a, new(rQty, Id().ToString("N")), new(rQty, rQty, "QTY10", "Buy 2+ 10%", "Quantity", 1000, 0, 2, null, null, today, today.AddDays(5), 1, true, "PROMO", false, null, true, "Bulk promo")), f.Manager);
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountRuleAsync(a, new(rProd, Id().ToString("N")), new(rProd, rProd, "PROD10", "Product 10 off", "Product", 0, 1000, 1, f.Variant, null, null, null, 2, true, "LOYALTY", false, null, true, "Loyalty")), f.Manager);
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountRuleAsync(a, new(rNoStack, Id().ToString("N")), new(rNoStack, rNoStack, "NOSTACK", "15% solo", "Scheduled", 1500, 0, 1, null, null, today, today, 1, false, "PROMO", false, null, true, "Solo promo")), f.Manager);
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountRuleAsync(a, new(rDisc, Id().ToString("N")), new(rDisc, rDisc, "MGR25", "Discretionary 25", "Discretionary", 0, 2500, 1, null, null, null, null, 3, true, "DISC", false, null, true, "Manager comp")), f.Manager);
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscountRuleAsync(a, new(rTooBig, Id().ToString("N")), new(rTooBig, rTooBig, "HUGE40", "40% over cap", "Scheduled", 4000, 0, 1, null, null, today, today, 1, false, null, false, null, true, "Too big")), f.Manager);

        // Non-stackable combination refused
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(Id(), Id().ToString("N")), new(f.At(1), Id(), new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rQty, rNoStack }))));
        // Over combined max bps (40% > 30%) refused
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(Id(), Id().ToString("N")), new(f.At(1), Id(), new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rTooBig }))));
        // Discretionary above threshold 500 refused without independent approval
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(Id(), Id().ToString("N")), new(f.At(1), Id(), new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rDisc }))));

        // Compatible stackable rules (QTY10 + PROD10 + approved MGR25) on 2x20000 = 40000:
        // Prio 1 QTY10 = 10% of 40000 = 4000 (net 36000); Prio 2 PROD10 = 1000 (net 35000); Prio 3 MGR25 = 2500 (net 32500); total discount 7500 <= 30% (12000) and <= 10000 cap!
        var discApp = Id();
        await f.Call("approve-cash-operation", (s, a) => s.ApproveDiscretionaryDiscountAsync(a, new(discApp, Id().ToString("N")), new(discApp, discApp, f.ShiftId, f.Cashier, 2500, "VIP recovery")), f.Manager);
        var discovered = await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.DiscountApprovalsAsync(w, null, t), f.Manager);
        Assert.True(Assert.Single(discovered).CurrentApproverEligible);
        await f.Sql("DELETE FROM branch_grants WHERE \"BranchId\"=@b AND \"ActorId\"=@manager AND \"Feature\"='sales' AND \"Action\"='approve-cash-operation'", ("manager", f.Manager));
        var blockedSale = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(blockedSale, Id().ToString("N")),
            new(f.At(1), blockedSale, new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rQty, rProd, rDisc }, discApp))));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b AND sale_id=@sale", ("sale", blockedSale)));
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@id,@manager,@b,'sales','approve-cash-operation')",
            ("id", Id()), ("manager", f.Manager));
        var saleDisc = Id();
        var resDisc = await f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(saleDisc, Id().ToString("N")), new(f.At(1), saleDisc, new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rQty, rProd, rDisc }, discApp)));
        Assert.Equal(32500L, JsonDocument.Parse(resDisc.Json).RootElement.GetProperty("totalCentavos").GetInt64());
        Assert.Equal(7500L, await f.Scalar<long>("SELECT discount_total_centavos FROM sales_order_pricing WHERE branch_id=@b AND sale_id=@id", ("id", saleDisc)));
        // Single-use discount approval cannot be reused
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.ConfirmPricedCartAsync(a, new(Id(), Id().ToString("N")), new(f.At(1), Id(), new[] { new CartLine(f.Variant, f.Revision, 2) }, "Counter", null, new[] { rDisc }, discApp))));
    }

    [Fact]
    public async Task Approved_customer_credit_authorizes_preparation_with_real_AR_and_zero_fake_tender()
    {
        await using var f = await Fixture.Create(); await f.Open();
        // Seed customer, AR account, ar_invoice posting map, and branch ERP credit policy (limit 15000)
        var customer = Id(); var arAcc = Id();
        await f.Sql("INSERT INTO erp_party(branch_id,party_id,name,supplier,customer,active) VALUES(@b,@id,'Corporate Cafe Client',false,true,true)", ("id", customer));
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'ar-control',true,'asset')", ("id", arAcc));
        await f.Sql("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,'ar_invoice',@d,@c,true)", ("d", arAcc), ("c", f.TenderControl));
        await f.Sql("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,15000,1,'Branch AR policy',@mgr,now())", ("mgr", f.Manager));

        var saleId = Id();
        await f.Call("confirm", (s, a) => s.ConfirmAsync(a, Request(), new(f.At(1), saleId, f.Variant, f.Revision, 1))); // total 10000

        var proposalId = Id();
        await f.Call("confirm-cart", (s, a) => s.ProposeCreditPreparationAsync(a, new(proposalId, "credit-proposal"),
            new(proposalId, proposalId, f.At(1), saleId, 1, customer, null, "Corporate customer requested credit")));
        var proposals = await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.CreditPrepProposalsAsync(w, t), f.Manager);
        var proposal = Assert.Single(proposals);
        Assert.Equal(proposalId, proposal.ProposalId);
        Assert.Equal(customer, proposal.CustomerId);
        Assert.Equal(10000L, proposal.ProposedAmountCentavos);
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM erp_open_document WHERE branch_id=@b AND party_id=@customer", ("customer", customer)));

        // Default pay-before-prep: cannot authorize credit prep when policy absent/disabled
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-cash-operation", (s, a) => s.AuthorizeCreditPreparationAsync(a, new(Id(), Id().ToString("N")), new(Id(), Id(), saleId, 1, customer, Id(), 1, "CR-001", "Corporate tab", proposalId)), f.Manager));

        // Publish enabled credit-prep policy (max per order 20000)
        var polId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishCreditPrepPolicyAsync(a, new(polId, Id().ToString("N")), new(polId, polId, null, true, 20000, "Allow approved corporate credit")), f.Manager);

        // Authorize credit prep -> creates real AR open document + balanced ar_invoice journal + kitchen ticket, with ZERO sales_tender rows!
        var entId = Id(); var arDocId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.AuthorizeCreditPreparationAsync(a, new(entId, Id().ToString("N")), new(entId, entId, saleId, 1, customer, arDocId, 1, "CR-001", "Approved corporate account", proposalId)), f.Manager);
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM sales_tender WHERE branch_id=@b AND sale_id=@id", ("id", saleId)));
        Assert.Equal(10000L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@doc AND kind='AR'", ("doc", arDocId)));
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND subject_id=@doc AND posting_type='ar_invoice'", ("doc", arDocId)));

        await using (var queueDb = new Cafe.Api.Persistence.CafeDbContext(
            new DbContextOptionsBuilder<Cafe.Api.Persistence.CafeDbContext>().UseNpgsql(f.ConnectionString).Options))
        {
            var queueJson = await queueDb.Database.SqlQuery<string>(OperatorProjections.KitchenQueueSql(f.Branch)).SingleAsync();
            using var queue = JsonDocument.Parse(queueJson);
            var ticket = Assert.Single(queue.RootElement.EnumerateArray());
            Assert.Equal(saleId, ticket.GetProperty("saleId").GetGuid());
            Assert.Equal("AuthorizedCredit", ticket.GetProperty("preparationEvidence").GetString());
            var otherBranchJson = await queueDb.Database.SqlQuery<string>(OperatorProjections.KitchenQueueSql(Id())).SingleAsync();
            Assert.Empty(JsonDocument.Parse(otherBranchJson).RootElement.EnumerateArray());
        }

        // Kitchen acknowledges, prepares (consumes stock + posts COGS!), marks ready, and fulfills WITHOUT pretending credit is payment!
        var outboxId = await f.Scalar<Guid>("SELECT outbox_id FROM sales_ticket WHERE branch_id=@b AND sale_id=@id", ("id", saleId));
        await f.Call("kitchen-ack", (s, a) => s.AcknowledgeAsync(a, Request(), new(saleId, 2, outboxId)), f.Kitchen);
        await f.Call("prepare", (s, a) => s.PrepareAsync(a, Request(), new(saleId, 3)), f.Kitchen);
        await f.Call("ready", (s, a) => s.ReadyAsync(a, Request(), new(saleId, 4)), f.Kitchen);
        await f.Call("fulfill", (s, a) => s.FulfillAsync(a, Request(), new(saleId, 5)));
        Assert.Equal("Fulfilled", await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b AND sale_id=@id", ("id", saleId)));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM sales_tender WHERE branch_id=@b AND sale_id=@id", ("id", saleId)));

        // Second credit order of 10000 exceeds customer's 15000 credit limit (10000 + 10000 = 20000 > 15000) -> REFUSED!
        var sale2 = Id();
        await f.Call("confirm", (s, a) => s.ConfirmAsync(a, Request(), new(f.At(1), sale2, f.Variant, f.Revision, 1)));
        var proposal2 = Id();
        await f.Call("confirm-cart", (s, a) => s.ProposeCreditPreparationAsync(a, new(proposal2, "credit-proposal-2"),
            new(proposal2, proposal2, f.At(1), sale2, 1, customer, null, "Second corporate credit request")));
        var ent2 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-cash-operation", (s, a) => s.AuthorizeCreditPreparationAsync(a, new(ent2, Id().ToString("N")), new(ent2, ent2, sale2, 1, customer, Id(), 1, "CR-002", "Exceeds limit", proposal2)), f.Manager));
    }
}
#endif
