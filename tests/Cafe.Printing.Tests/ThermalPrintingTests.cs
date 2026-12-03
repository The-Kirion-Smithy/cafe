using System.Text;
using Cafe.Printing;
using Xunit;

namespace Cafe.Printing.Tests;

public sealed class ThermalPrintingTests
{
    private sealed class FakeTransport : IThermalPrinterTransport
    {
        private readonly Queue<ThermalPrintResult> _results;
        public List<byte[]> SentPayloads { get; } = new();
        public string TransportKind => "fake-bt-spp";

        public FakeTransport(params ThermalPrintResult[] results) => _results = new(results);

        public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>([
                new("AA:BB:CC:DD:EE:01", "Generic 80mm POS-80", "bluetooth-classic-spp", true),
                new("AA:BB:CC:DD:EE:02", "Mobile 58mm Printer", "bluetooth-classic-spp", true)
            ]);

        public Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default)
        {
            SentPayloads.Add(payload);
            var next = _results.Count > 0
                ? _results.Dequeue()
                : new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, "Delivered", 1, DateTimeOffset.UtcNow);
            return Task.FromResult(next);
        }
    }

    [Fact]
    public void EscPosBuilder_GeneratesValid80mmAnd58mmCommands_AndBlocksDrawerKickByDefault()
    {
        var bytes80 = new EscPosBuilder(ThermalPaperWidth.Width80mm, ThermalCodePage.Cp437)
            .Initialize()
            .Align(ThermalAlign.Center)
            .Bold(true)
            .Line("CAFE ERP 80MM TEST")
            .Bold(false)
            .Pair("Iced Spanish Latte with Oat Milk Extra Shot", "PHP 245.00")
            .Rule()
            .Feed(3)
            .Cut()
            .ToBytes();

        // Starts with ESC @ (0x1B 0x40) + ESC t 0 (0x1B 0x74 0x00)
        Assert.Equal(0x1B, bytes80[0]);
        Assert.Equal(0x40, bytes80[1]);
        Assert.Equal(0x1B, bytes80[2]);
        Assert.Equal(0x74, bytes80[3]);
        Assert.Equal(0x00, bytes80[4]);
        // Ends with GS V 66 0 (partial cut)
        Assert.Equal(new byte[] { 0x1D, 0x56, 0x42, 0x00 }, bytes80[^4..]);
        Assert.False(NativePrintBridgeGuard.ContainsCashDrawerKick(bytes80));

        var ascii80 = Encoding.ASCII.GetString(bytes80);
        Assert.Contains("CAFE ERP 80MM TEST", ascii80);
        Assert.Contains("PHP 245.00", ascii80);

        // 58mm mode wraps cleanly at 32 columns
        var wrapped58 = EscPosBuilder.Wrap("VeryLongEspressoBeverageName With Extra Caramel Syrup", 32);
        Assert.All(wrapped58, line => Assert.True(line.Length <= 32));

        // Cash drawer kick is forbidden unless explicitly enabled
        var builder = new EscPosBuilder();
        Assert.Throws<InvalidOperationException>(() => builder.CashDrawerKick(allowedByConfig: false));
        var kickBytes = builder.CashDrawerKick(allowedByConfig: true).ToBytes();
        Assert.True(NativePrintBridgeGuard.ContainsCashDrawerKick(kickBytes));
    }

    [Fact]
    public void ThermalReceiptFormatter_RendersOriginalReprintOvernightAndConfidentialBlindCount()
    {
        var basePayload = new ShiftCloseSummaryPrintPayload(
            BranchName: "Makati Flagship",
            TerminalCode: "POS-01",
            CashierName: "Maria Santos",
            BusinessDate: new DateOnly(2026, 12, 4),
            OpenedAt: new DateTimeOffset(2026, 12, 4, 22, 0, 0, TimeSpan.FromHours(8)),
            ClosedAt: new DateTimeOffset(2026, 12, 5, 1, 30, 0, TimeSpan.FromHours(8)),
            ClosingSequence: 17,
            GrossSalesCentavos: 125000,
            DiscountsCentavos: 5000,
            RefundsCentavos: 10000,
            VoidsCentavos: 0,
            NetSalesCentavos: 110000,
            Tenders: [new("CASH", 70000, 4), new("GCASH", 40000, 2)],
            OpeningFloatCentavos: 50000,
            CashSalesCentavos: 70000,
            CashRefundsCentavos: 10000,
            CashExpensesCentavos: 15000,
            CashDropsCentavos: 0,
            ExpectedCashCentavos: null,
            BlindCountedCashCentavos: 94000,
            VarianceCentavos: null,
            OrderCount: 6,
            RefundCount: 1,
            VoidCount: 0,
            IsReprint: false);

        var origText = Encoding.ASCII.GetString(ThermalReceiptFormatter.FormatShiftClose(basePayload));
        Assert.Contains("INTERNAL NON-FISCAL SUMMARY", origText);
        Assert.Contains("*** ORIGINAL ***", origText);
        Assert.Contains("Overnight Shift: Crossed Midnight", origText);
        Assert.Contains("Closing Seq:", origText);
        Assert.Contains("#17", origText);
        Assert.Contains("MANAGER REVIEW", origText);
        Assert.Contains("CONFIDENTIAL", origText);
        Assert.Contains("NOT AN OFFICIAL TAX RECEIPT", origText);

        var reprintPayload = basePayload with
        {
            ExpectedCashCentavos = 95000,
            VarianceCentavos = -1000,
            IsReprint = true,
            CopyNumber = 2,
            ReprintActor = "Store Manager",
            ReprintReason = "Paper jam during original print"
        };
        var copyText = Encoding.ASCII.GetString(ThermalReceiptFormatter.FormatShiftClose(reprintPayload));
        Assert.Contains("*** COPY / REPRINT #2 ***", copyText);
        Assert.Contains("Reprint By: Store Manager", copyText);
        Assert.Contains("Paper jam during original print", copyText);
        Assert.Contains("PHP -10.00", copyText);

        var testBytes = ThermalReceiptFormatter.FormatTestPrint(new("Makati Flagship", "POS-01", "Generic 80mm", ThermalPaperWidth.Width80mm, ThermalCodePage.Cp437, DateTimeOffset.UtcNow));
        var testText = Encoding.ASCII.GetString(testBytes);
        Assert.Contains("THERMAL PRINTER TEST", testText);
        Assert.Contains("80mm (48 cols)", testText);
        Assert.Contains("123456789012345678901234567890123456789012345678", testText);
    }

    [Fact]
    public async Task Coordinator_RetriesPreWriteConnectFailure_ButNeverAutoRetriesUncertainOrOutOfPaper()
    {
        var target = new ThermalPrinterTarget("AA:BB:CC:DD:EE:01", "POS-80", "bluetooth-classic-spp");
        var payload = ThermalReceiptFormatter.FormatTestPrint(new("Branch A", "POS-01", "POS-80", ThermalPaperWidth.Width80mm, ThermalCodePage.Cp437, DateTimeOffset.UtcNow));

        // 1. Pre-write disconnect retries once and delivers cleanly
        var recoverTransport = new FakeTransport(
            new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "RFCOMM socket connect timeout", 1, DateTimeOffset.UtcNow),
            new(ThermalPrintOutcomeStatus.Delivered, null, "Flushed 312 bytes", 1, DateTimeOffset.UtcNow));
        var coordRecover = new ThermalPrintCoordinator(recoverTransport, maxConnectAttempts: 2);
        var resRecover = await coordRecover.PrintAsync(target, payload);
        Assert.Equal(ThermalPrintOutcomeStatus.Delivered, resRecover.Status);
        Assert.Equal(2, resRecover.Attempts);
        Assert.Equal(2, recoverTransport.SentPayloads.Count);

        // 2. Mid-write drop returns Uncertain IMMEDIATELY without blind auto-retry (prevents silent double-print)
        var uncertainTransport = new FakeTransport(
            new(ThermalPrintOutcomeStatus.Uncertain, "WRITE_DROPPED", "Bluetooth stream closed mid-transfer", 1, DateTimeOffset.UtcNow),
            new(ThermalPrintOutcomeStatus.Delivered, null, "Should not be attempted", 1, DateTimeOffset.UtcNow));
        var coordUncertain = new ThermalPrintCoordinator(uncertainTransport, maxConnectAttempts: 3);
        var resUncertain = await coordUncertain.PrintAsync(target, payload);
        Assert.Equal(ThermalPrintOutcomeStatus.Uncertain, resUncertain.Status);
        Assert.Equal(1, resUncertain.Attempts);
        Assert.Single(uncertainTransport.SentPayloads);

        // 3. Out-of-paper returns Failed immediately without blind retry loop
        var paperTransport = new FakeTransport(
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "OUT_OF_PAPER", "Printer reported paper end", 1, DateTimeOffset.UtcNow));
        var coordPaper = new ThermalPrintCoordinator(paperTransport, maxConnectAttempts: 3);
        var resPaper = await coordPaper.PrintAsync(target, payload);
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, resPaper.Status);
        Assert.Equal("OUT_OF_PAPER", resPaper.ErrorCode);
        Assert.Equal(1, resPaper.Attempts);
    }

    [Fact]
    public void NativePrintBridgeGuard_EnforcesOriginScopeActionAndDrawerKickBoundaries()
    {
        var approved = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var validPayload = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("OK").Cut().ToBytes());
        var kickPayload = Convert.ToBase64String(new EscPosBuilder().Initialize().CashDrawerKick(true).Cut().ToBytes());

        // Reject HTTP or foreign origin
        var badHttp = NativePrintBridgeGuard.Validate(approved, "http://pos.cafe.internal/", new("discover", branchId, "POS-01"), branchId, "POS-01");
        Assert.False(badHttp.Allowed);
        Assert.Equal("ORIGIN_DENIED", badHttp.Code);

        var badOrigin = NativePrintBridgeGuard.Validate(approved, "https://evil.example/", new("discover", branchId, "POS-01"), branchId, "POS-01");
        Assert.False(badOrigin.Allowed);
        Assert.Equal("ORIGIN_DENIED", badOrigin.Code);

        // Reject unknown/arbitrary command
        var badAction = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos", new("exec-shell", branchId, "POS-01"), branchId, "POS-01");
        Assert.False(badAction.Allowed);
        Assert.Equal("ACTION_DENIED", badAction.Code);

        // Reject cross-branch and cross-terminal requests
        var badBranch = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos", new("discover", Guid.NewGuid(), "POS-01"), branchId, "POS-01");
        Assert.False(badBranch.Allowed);
        Assert.Equal("BRANCH_MISMATCH", badBranch.Code);

        var badTerm = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos", new("discover", branchId, "POS-99"), branchId, "POS-01");
        Assert.False(badTerm.Allowed);
        Assert.Equal("TERMINAL_MISMATCH", badTerm.Code);

        // Reject hidden ESC p drawer kick bytes when cash drawer kick is disabled
        var badKick = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, kickPayload),
            branchId, "POS-01", cashDrawerKickEnabled: false);
        Assert.False(badKick.Allowed);
        Assert.Equal("UNAUTHORIZED_DRAWER_KICK", badKick.Code);

        // Accept valid same-origin print-job
        var ok = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, validPayload),
            branchId, "POS-01", cashDrawerKickEnabled: false);
        Assert.True(ok.Allowed);
        Assert.NotNull(ok.DecodedPayload);
        Assert.True(ok.DecodedPayload!.Length > 4);
    }

    [Fact]
    public async Task ThermalPrintBridgeDispatcher_RoutesAllowedActions_AndBlocksCrossOriginAndUncertainSilencing()
    {
        var approved = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var transport = new FakeTransport(
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, "Test OK", 1, DateTimeOffset.UtcNow),
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED", "Drop mid-write", 1, DateTimeOffset.UtcNow));
        var bridge = new ThermalPrintBridgeDispatcher(transport);

        // 1. Discover paired devices on approved origin
        var discJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"ok\":true", discJson);
        Assert.Contains("Generic 80mm POS-80", discJson);

        // 2. Configure printer + status reflects config
        var cfgJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"POS-01","printerAddress":"AA:BB:CC:DD:EE:01","printerName":"Generic 80mm","paperWidthMm":80}""");
        Assert.Contains("\"configured\":true", cfgJson);

        var stJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"status","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"paperWidthMm\":80", stJson);

        // 3. Test print succeeds
        var tpJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"test-print","branchId":"{{branchId}}","terminalId":"POS-01","printerAddress":"AA:BB:CC:DD:EE:01","printerName":"Generic 80mm","paperWidthMm":80}""");
        Assert.Contains("\"status\":\"Delivered\"", tpJson);

        // 4. Print job encountering mid-write interruption surfaces Uncertain (ok:false)
        var b64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("SHIFT CLOSE").Cut().ToBytes());
        var jobJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"POS-01","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}"}""");
        Assert.Contains("\"ok\":false", jobJson);
        Assert.Contains("\"status\":\"Uncertain\"", jobJson);

        // 5. Foreign origin rejected without touching transport
        var evilJson = await bridge.HandleAsync(approved, "https://evil.example/pos", branchId, "POS-01",
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"code\":\"ORIGIN_DENIED\"", evilJson);
    }

    [Fact]
    public async Task WindowsRawPrinterTransport_EnumeratesSafely_AndFailsClosedOnMissingQueue()
    {
        var transport = new WindowsRawPrinterTransport();
        var discovered = await transport.DiscoverPairedAsync();
        Assert.NotNull(discovered);

        var target = new ThermalPrinterTarget("NonExistent_Cafe_Thermal_Queue_99999", "Missing", "WindowsQueue");
        var res = await transport.SendEscPosAsync(target, new EscPosBuilder().Initialize().Line("TEST").Cut().ToBytes(), TimeSpan.FromSeconds(5));
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, res.Status);
        Assert.Equal(OperatingSystem.IsWindows() ? "CONNECT_FAILED" : "UNSUPPORTED_OS", res.ErrorCode);
    }
}
