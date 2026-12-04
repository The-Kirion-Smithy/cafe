#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System;
using System.Text.Json;
using System.Threading.Tasks;
using Cafe.Api.Modules.Sales;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Native_customer_receipt_and_kitchen_ticket_thermal_print_jobs_enqueue_non_fiscal_payloads_and_audited_reprints()
    {
        await using var f = await Fixture.Create(); await f.Open();
        var saleId = Id();
        await f.Call("confirm-cart", (s, a) => s.ConfirmCartAsync(a, new(saleId, "ord-print"),
            new(f.At(1), saleId, new[] { new CartLine(f.Variant, f.Revision, 2) })));

        // Enqueue original non-fiscal Customer Receipt thermal print job
        var rJob1 = Id(); var rSrc1 = Id();
        var r1 = await f.Call("confirm-cart", (s, a) => s.RequestCustomerReceiptThermalPrintAsync(a, new(rSrc1, "rcpt-1"),
            new(rSrc1, rJob1, saleId, f.Terminal, "Customer receipt original")));
        var r1Json = JsonDocument.Parse(r1.Json).RootElement;
        Assert.Equal("CustomerReceipt", r1Json.GetProperty("documentKind").GetString());
        Assert.False(r1Json.GetProperty("isReprint").GetBoolean());
        Assert.Equal(0, r1Json.GetProperty("copyNumber").GetInt32());
        var payload1 = await f.Scalar<string>("SELECT payload_json FROM sales_thermal_print_job WHERE branch_id=@b AND job_id=@id", ("id", rJob1));
        Assert.Contains("NOT A BIR OFFICIAL RECEIPT", payload1);

        // Second request produces audited COPY #1 reprint
        var rJob2 = Id(); var rSrc2 = Id();
        var r2 = await f.Call("confirm-cart", (s, a) => s.RequestCustomerReceiptThermalPrintAsync(a, new(rSrc2, "rcpt-2"),
            new(rSrc2, rJob2, saleId, f.Terminal, "Guest requested extra copy")));
        var r2Json = JsonDocument.Parse(r2.Json).RootElement;
        Assert.True(r2Json.GetProperty("isReprint").GetBoolean());
        Assert.Equal(1, r2Json.GetProperty("copyNumber").GetInt32());

        // Enqueue Kitchen Ticket thermal print job (original + copy #1)
        var kJob1 = Id(); var kSrc1 = Id();
        var k1 = await f.Call("confirm-cart", (s, a) => s.RequestKitchenTicketThermalPrintAsync(a, new(kSrc1, "kot-1"),
            new(kSrc1, kJob1, saleId, f.Terminal, null, "Initial barista prep ticket")));
        var k1Json = JsonDocument.Parse(k1.Json).RootElement;
        Assert.Equal("KitchenTicket", k1Json.GetProperty("documentKind").GetString());
        Assert.False(k1Json.GetProperty("isReprint").GetBoolean());
        var kPayload = await f.Scalar<string>("SELECT payload_json FROM sales_thermal_print_job WHERE branch_id=@b AND job_id=@id", ("id", kJob1));
        Assert.Contains("INTERNAL KITCHEN ORDER TICKET", kPayload);
        Assert.Contains("Coffee", kPayload);

        // Native delivery outcome lifecycle works on KitchenTicket jobs too (Pending -> Delivered)
        var repSrc = Id();
        await f.Call("close", (s, a) => s.ReportPrintOutcomeAsync(a, new(repSrc, "kot-deliv"), new(repSrc, kJob1, "Delivered", null)));
        Assert.Equal("Delivered", await f.Scalar<string>("SELECT status FROM sales_thermal_print_job WHERE branch_id=@b AND job_id=@id", ("id", kJob1)));
    }
}
#endif
