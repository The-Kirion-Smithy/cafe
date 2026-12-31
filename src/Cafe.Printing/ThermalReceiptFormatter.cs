using System.Globalization;

namespace Cafe.Printing;

public sealed record TenderSummaryLine(string Method, long AmountCentavos, int Count);

public sealed record ShiftCloseSummaryPrintPayload(
    string BranchName,
    string TerminalCode,
    string CashierName,
    DateOnly BusinessDate,
    DateTimeOffset OpenedAt,
    DateTimeOffset ClosedAt,
    long ClosingSequence,
    long GrossSalesCentavos,
    long DiscountsCentavos,
    long RefundsCentavos,
    long VoidsCentavos,
    long NetSalesCentavos,
    IReadOnlyList<TenderSummaryLine> Tenders,
    long OpeningFloatCentavos,
    long CashSalesCentavos,
    long CashRefundsCentavos,
    long CashExpensesCentavos,
    long CashDropsCentavos,
    long? ExpectedCashCentavos,
    long? BlindCountedCashCentavos,
    long? VarianceCentavos,
    int OrderCount,
    int RefundCount,
    int VoidCount,
    bool IsReprint = false,
    int CopyNumber = 0,
    string? ReprintReason = null,
    string? ReprintActor = null);

public sealed record CustomerReceiptLine(string Name, decimal Quantity, long LineTotalCentavos, string? ModifiersSummary = null);

public sealed record CustomerReceiptPrintPayload(
    string BranchName,
    string OrderReference,
    string CashierName,
    DateTimeOffset RecordedAt,
    IReadOnlyList<CustomerReceiptLine> Lines,
    long SubtotalCentavos,
    long DiscountCentavos,
    long TotalCentavos,
    IReadOnlyList<TenderSummaryLine> Tenders,
    long ChangeCentavos,
    bool IsReprint = false,
    int CopyNumber = 0);

public sealed record KitchenTicketLine(string Station, string Description, int Quantity);

public sealed record KitchenTicketPrintPayload(
    string BranchName,
    string OrderReference,
    string Station,
    DateTimeOffset RecordedAt,
    IReadOnlyList<KitchenTicketLine> Items,
    bool IsReprint = false,
    int CopyNumber = 0);

public sealed record ThermalTestPrintPayload(
    string BranchName,
    string TerminalCode,
    string PrinterName,
    ThermalPaperWidth PaperWidth,
    ThermalCodePage CodePage,
    DateTimeOffset PrintedAtUtc);

public static class ThermalReceiptFormatter
{
    private static string Php(long centavos) =>
        "PHP " + (centavos / 100m).ToString("#,##0.00", CultureInfo.InvariantCulture);

    public static byte[] FormatShiftClose(ShiftCloseSummaryPrintPayload p, ThermalPaperWidth width = ThermalPaperWidth.Width80mm, ThermalCodePage codePage = ThermalCodePage.Cp437)
    {
        var b = new EscPosBuilder(width, codePage).Initialize();
        b.Align(ThermalAlign.Center)
         .Bold(true).DoubleSize(false, true).Line(p.BranchName)
         .DoubleSize(false, false).Line("CASHIER SHIFT CLOSE SUMMARY")
         .Line("INTERNAL NON-FISCAL SUMMARY")
         .Line(p.IsReprint ? $"*** COPY / REPRINT #{Math.Max(1, p.CopyNumber)} ***" : "*** ORIGINAL ***")
         .Bold(false)
         .Rule('=');

        b.Align(ThermalAlign.Left)
         .Pair("Closing Seq:", $"#{p.ClosingSequence}")
         .Pair("Terminal:", p.TerminalCode)
         .Pair("Cashier:", p.CashierName)
         .Pair("Business Date:", p.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
         .Pair("Opened:", p.OpenedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
         .Pair("Closed:", p.ClosedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (p.OpenedAt.Date != p.ClosedAt.Date)
            b.Line("Overnight Shift: Crossed Midnight");
        b.Rule();

        b.Bold(true).Line("SALES SUMMARY").Bold(false)
         .Pair("Gross Sales", Php(p.GrossSalesCentavos))
         .Pair("Discounts", Php(p.DiscountsCentavos))
         .Pair("Refunds", Php(p.RefundsCentavos))
         .Pair("Voids", Php(p.VoidsCentavos))
         .Bold(true).Pair("NET SALES", Php(p.NetSalesCentavos)).Bold(false)
         .Pair("Orders / Refunds / Voids", $"{p.OrderCount} / {p.RefundCount} / {p.VoidCount}")
         .Rule();

        var revealExpectedCash = p.ExpectedCashCentavos.HasValue;

        b.Bold(true).Line("PAYMENT BREAKDOWN").Bold(false);
        if (p.Tenders.Count == 0)
            b.Line("(No tenders recorded)");
        else
            foreach (var t in p.Tenders)
            {
                var isCashTender = t.Method.Contains("CASH", StringComparison.OrdinalIgnoreCase);
                b.Pair($"{t.Method} ({t.Count})", !revealExpectedCash && isCashTender ? "MANAGER REVIEW" : Php(t.AmountCentavos));
            }
        b.Rule();

        b.Bold(true).Line("CASH DRAWER SUMMARY").Bold(false)
         .Pair("Opening Float", Php(p.OpeningFloatCentavos));
        if (revealExpectedCash)
        {
            b.Pair("Cash Sales", Php(p.CashSalesCentavos))
             .Pair("Cash Refunds", Php(-p.CashRefundsCentavos))
             .Pair("Cash Expenses", Php(-p.CashExpensesCentavos))
             .Pair("Cash Drops/Transfers", Php(-p.CashDropsCentavos))
             .Pair("Expected Closing Cash", Php(p.ExpectedCashCentavos!.Value));
        }
        else
        {
            b.Pair("Cash Breakdown", "MANAGER REVIEW")
             .Pair("Expected Closing Cash", "MANAGER REVIEW");
        }
        if (p.BlindCountedCashCentavos.HasValue)
            b.Pair("Blind Counted Cash", Php(p.BlindCountedCashCentavos.Value));
        if (revealExpectedCash && p.VarianceCentavos.HasValue)
            b.Bold(true).Pair("Cash Variance", Php(p.VarianceCentavos.Value)).Bold(false);
        else
            b.Pair("Cash Variance", "CONFIDENTIAL");
        b.Rule();

        if (p.IsReprint)
        {
            b.Line($"Reprint By: {p.ReprintActor ?? "Authorized Manager"}");
            if (!string.IsNullOrWhiteSpace(p.ReprintReason))
                b.Line($"Reason: {p.ReprintReason}");
            b.Rule();
        }

        b.Align(ThermalAlign.Center)
         .Line("NOT AN OFFICIAL TAX RECEIPT")
         .Line("Internal Shift Control Copy")
         .Feed(4)
         .Cut();
        return b.ToBytes();
    }

    public static byte[] FormatCustomerReceipt(CustomerReceiptPrintPayload p, ThermalPaperWidth width = ThermalPaperWidth.Width80mm, ThermalCodePage codePage = ThermalCodePage.Cp437)
    {
        var b = new EscPosBuilder(width, codePage).Initialize();
        b.Align(ThermalAlign.Center)
         .Bold(true).DoubleSize(false, true).Line(p.BranchName)
         .DoubleSize(false, false).Line("INTERNAL NON-FISCAL RECEIPT")
         .Line(p.IsReprint ? $"*** REPRINT #{Math.Max(1, p.CopyNumber)} ***" : "CUSTOMER ACKNOWLEDGMENT")
         .Bold(false)
         .Rule('=');

        b.Align(ThermalAlign.Left)
         .Pair("Order Ref:", p.OrderReference)
         .Pair("Cashier:", p.CashierName)
         .Pair("Time:", p.RecordedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
         .Rule();

        foreach (var line in p.Lines)
        {
            b.Pair($"{line.Quantity:0.##}x {line.Name}", Php(line.LineTotalCentavos));
            if (!string.IsNullOrWhiteSpace(line.ModifiersSummary))
                b.Line("  + " + line.ModifiersSummary);
        }
        b.Rule()
         .Pair("Subtotal", Php(p.SubtotalCentavos));
        if (p.DiscountCentavos != 0)
            b.Pair("Discount", Php(-p.DiscountCentavos));
        b.Bold(true).Pair("TOTAL", Php(p.TotalCentavos)).Bold(false);
        foreach (var t in p.Tenders)
            b.Pair(t.Method, Php(t.AmountCentavos));
        b.Pair("Change", Php(p.ChangeCentavos))
         .Rule()
         .Align(ThermalAlign.Center)
         .Line("INTERNAL NON-FISCAL RECEIPT")
         .Line("Thank you!")
         .Feed(4)
         .Cut();
        return b.ToBytes();
    }

    public static byte[] FormatTestPrint(ThermalTestPrintPayload p)
    {
        var b = new EscPosBuilder(p.PaperWidth, p.CodePage).Initialize();
        var ruler = new string(Enumerable.Range(1, b.Columns).Select(i => (char)('0' + (i % 10))).ToArray());
        b.Align(ThermalAlign.Center)
         .Bold(true).Line("THERMAL PRINTER TEST")
         .Line("INTERNAL NON-FISCAL DIAGNOSTIC").Bold(false)
         .Rule('=')
         .Align(ThermalAlign.Left)
         .Pair("Branch:", p.BranchName)
         .Pair("Terminal:", p.TerminalCode)
         .Pair("Printer:", p.PrinterName)
         .Pair("Paper Width:", $"{(int)p.PaperWidth}mm ({b.Columns} cols)")
         .Pair("Code Page:", p.CodePage.ToString())
         .Pair("Printed UTC:", p.PrintedAtUtc.ToString("yyyy-MM-dd HH:mm:ssZ", CultureInfo.InvariantCulture))
         .Rule()
         .Line(ruler)
         .Rule()
         .Align(ThermalAlign.Center)
         .Line("ESC/POS Transport OK")
         .Feed(4)
         .Cut();
        return b.ToBytes();
    }

    public static byte[] FormatKitchenTicket(KitchenTicketPrintPayload p, ThermalPaperWidth width = ThermalPaperWidth.Width80mm, ThermalCodePage codePage = ThermalCodePage.Cp437)
    {
        var b = new EscPosBuilder(width, codePage).Initialize();
        b.Align(ThermalAlign.Center)
         .Bold(true).DoubleSize(false, true).Line("KITCHEN ORDER TICKET")
         .DoubleSize(false, false).Line(p.BranchName)
         .Line(p.IsReprint ? $"*** REPRINT #{Math.Max(1, p.CopyNumber)} ***" : $"STATION: {p.Station}")
         .Bold(false)
         .Rule('=');

        b.Align(ThermalAlign.Left)
         .Pair("Ticket:", p.OrderReference)
         .Pair("Time:", p.RecordedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
         .Rule();

        foreach (var item in p.Items)
        {
            b.Bold(true).Line($"{item.Quantity}x {item.Description}").Bold(false);
            if (!string.IsNullOrWhiteSpace(item.Station) && !string.Equals(item.Station, p.Station, StringComparison.OrdinalIgnoreCase))
                b.Line($"   [{item.Station}]");
        }

        b.Rule()
         .Align(ThermalAlign.Center)
         .Line("INTERNAL KITCHEN TICKET")
         .Feed(4)
         .Cut();
        return b.ToBytes();
    }
}
