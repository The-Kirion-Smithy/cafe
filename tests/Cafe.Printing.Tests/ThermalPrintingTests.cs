using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cafe.Printing;
using Xunit;

namespace Cafe.Printing.Tests;

public sealed class ThermalPrintingTests
{
    [Fact]
    public void Job_without_browser_bytes_requires_native_server_verifier()
    {
        var branch = Guid.NewGuid();
        var origin = new Uri("https://pos.cafe.internal");
        var request = new NativePrintBridgeRequest("print-job", branch, "terminal", Guid.NewGuid(), "Local POS");
        Assert.Equal("PAYLOAD_REQUIRED", NativePrintBridgeGuard.Validate(origin, origin.AbsoluteUri, request, branch, "terminal").Code);
        Assert.True(NativePrintBridgeGuard.Validate(origin, origin.AbsoluteUri, request, branch, "terminal", authoritativePayloadRequired: true).Allowed);
        Assert.False(NativePrintBridgeGuard.Validate(origin, "https://foreign.example", request, branch, "terminal", authoritativePayloadRequired: true).Allowed);
        Assert.False(NativePrintBridgeGuard.Validate(origin, origin.AbsoluteUri, request with { JobId = null }, branch, "terminal", authoritativePayloadRequired: true).Allowed);
    }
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
        // Real-time cash drawer pulse DLE DC4 fn=1 (0x10 0x14 0x01) is also detected
        Assert.True(NativePrintBridgeGuard.ContainsCashDrawerKick(new byte[] { 0x1B, 0x40, 0x10, 0x14, 0x01, 0x00, 0x05 }));

        // Full cut (GS V 65 0) & DoubleSize (GS ! 0x11)
        var fullCutBytes = new EscPosBuilder(ThermalPaperWidth.Width58mm, ThermalCodePage.Cp858)
            .Initialize()
            .DoubleSize(true, true)
            .Line("Café Niño €5")
            .DoubleSize(false, false)
            .Pair("VeryLongItemLabel", "VeryLongRightColumnValueExceedingThirtyTwoColumns12345")
            .Rule('\x1B')
            .Cut(full: true)
            .ToBytes();
        Assert.Equal(new byte[] { 0x1B, 0x74, 0x13 }, fullCutBytes[2..5]); // ESC t 19 (CP858)
        Assert.Contains(fullCutBytes, b => b == 0x82); // 'é' in CP858
        Assert.Contains(fullCutBytes, b => b == 0xA4); // 'ñ' in CP858
        Assert.Contains(fullCutBytes, b => b == 0xD5); // '€' in CP858
        Assert.Equal(new byte[] { 0x1D, 0x56, 0x41, 0x00 }, fullCutBytes[^4..]); // GS V 65 0 (full cut)
        // Rule('\x1B') sanitized to 32 dashes (no raw ESC injected inside rule)
        Assert.Contains(new string('-', 32), Encoding.Latin1.GetString(fullCutBytes));

        // UTF-8 mode preserves multibyte text and strips DEL/C1 control characters
        var utf8Bytes = new EscPosBuilder(ThermalPaperWidth.Width80mm, ThermalCodePage.Utf8)
            .Initialize()
            .Line("Café\x7F\u0085Niño")
            .ToBytes();
        var utf8Str = Encoding.UTF8.GetString(utf8Bytes);
        Assert.Contains("CaféNiño", utf8Str, StringComparison.Ordinal);
        Assert.DoesNotContain("\x7F", utf8Str, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0085", utf8Str, StringComparison.Ordinal);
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
        Assert.Contains("Opening Float", origText);
        Assert.Contains("Blind Counted Cash", origText);
        Assert.Contains("MANAGER REVIEW", origText);
        Assert.Contains("CONFIDENTIAL", origText);
        Assert.Contains("NOT AN OFFICIAL TAX RECEIPT", origText);
        // Blind-count confidentiality: expected-cash arithmetic components MUST NOT be leaked on cashier copy
        Assert.DoesNotContain("Cash Sales", origText);
        Assert.DoesNotContain("Cash Refunds", origText);
        Assert.DoesNotContain("Cash Expenses", origText);
        Assert.DoesNotContain("Cash Drops/Transfers", origText);
        Assert.DoesNotContain("PHP 700.00", origText); // CASH tender amount must be redacted on cashier copy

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
        Assert.Contains("Cash Sales", copyText);
        Assert.Contains("Expected Closing Cash", copyText);
        Assert.Contains("PHP 950.00", copyText);
        Assert.Contains("PHP -10.00", copyText);

        var custBytes = ThermalReceiptFormatter.FormatCustomerReceipt(new CustomerReceiptPrintPayload(
            BranchName: "Makati Flagship",
            OrderReference: "ORD-20261204-001",
            CashierName: "Maria Santos",
            RecordedAt: new DateTimeOffset(2026, 12, 4, 14, 15, 0, TimeSpan.FromHours(8)),
            Lines: [new("Iced Latte", 2, 36000, "Oat Milk, Less Ice")],
            SubtotalCentavos: 36000,
            DiscountCentavos: 2000,
            TotalCentavos: 34000,
            Tenders: [new("CASH", 50000, 1)],
            ChangeCentavos: 16000,
            IsReprint: true,
            CopyNumber: 1));
        var custText = Encoding.ASCII.GetString(custBytes);
        Assert.Contains("INTERNAL NON-FISCAL RECEIPT", custText);
        Assert.Contains("*** REPRINT #1 ***", custText);
        Assert.Contains("2x Iced Latte", custText);
        Assert.Contains("+ Oat Milk, Less Ice", custText);
        Assert.Contains("PHP 340.00", custText);
        Assert.Contains("PHP 160.00", custText);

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

        // 4. Coordinator enforces AllowCashDrawerKick (default false) for both ESC p and DLE DC4 0x01
        var kickTransport = new FakeTransport();
        var coordKick = new ThermalPrintCoordinator(kickTransport);
        var escPKick = await coordKick.PrintAsync(target, new byte[] { 0x1B, 0x40, 0x1B, 0x70, 0x00, 0x19, 0xFA });
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, escPKick.Status);
        Assert.Equal("UNAUTHORIZED_DRAWER_KICK", escPKick.ErrorCode);
        var dleKick = await coordKick.PrintAsync(target, new byte[] { 0x1B, 0x40, 0x10, 0x14, 0x01, 0x00, 0x05 });
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, dleKick.Status);
        Assert.Equal("UNAUTHORIZED_DRAWER_KICK", dleKick.ErrorCode);
        Assert.Empty(kickTransport.SentPayloads);

        // 5. Coordinator rejects UNC printer path
        var uncRes = await coordKick.PrintAsync(new ThermalPrinterTarget(@"\\evil-host\smb-printer", "Evil", "WindowsQueue"), payload);
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, uncRes.Status);
        Assert.Equal("INVALID_TARGET", uncRes.ErrorCode);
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

        // Reject hidden ESC p and DLE DC4 0x01 drawer kick bytes when cash drawer kick is disabled
        var badKick = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, kickPayload),
            branchId, "POS-01", cashDrawerKickEnabled: false);
        Assert.False(badKick.Allowed);
        Assert.Equal("UNAUTHORIZED_DRAWER_KICK", badKick.Code);

        var dleKickB64 = Convert.ToBase64String(new byte[] { 0x1B, 0x40, 0x10, 0x14, 0x01, 0x00, 0x05 });
        var badDleKick = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, dleKickB64),
            branchId, "POS-01", cashDrawerKickEnabled: false);
        Assert.False(badDleKick.Allowed);
        Assert.Equal("UNAUTHORIZED_DRAWER_KICK", badDleKick.Code);

        // Reject UNC/SMB SSRF path, control characters, invalid base64, and oversized payload
        var badUnc = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("configure", branchId, "POS-01", null, @"\\attacker\share", "Bad", 80),
            branchId, "POS-01");
        Assert.False(badUnc.Allowed);
        Assert.Equal("INVALID_PRINTER", badUnc.Code);

        var badB64 = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, "!!!not-base64!!!"),
            branchId, "POS-01");
        Assert.False(badB64.Allowed);
        Assert.Equal("INVALID_BASE64", badB64.Code);

        var hugeB64 = Convert.ToBase64String(new byte[ThermalPrintCoordinator.MaxPayloadBytes + 1]);
        var badSize = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, hugeB64),
            branchId, "POS-01");
        Assert.False(badSize.Allowed);
        Assert.Equal("PAYLOAD_BOUNDS", badSize.Code);

        Assert.False(NativePrintBridgeGuard.TryParseJson("{invalid-json", out _));

        // Accept valid same-origin print-job
        var ok = NativePrintBridgeGuard.Validate(approved, "https://pos.cafe.internal/pos",
            new("print-job", branchId, "POS-01", jobId, "AA:BB:CC:DD:EE:01", "POS-80", 80, validPayload),
            branchId, "POS-01", cashDrawerKickEnabled: false);
        Assert.True(ok.Allowed);
        Assert.NotNull(ok.DecodedPayload);
        Assert.True(ok.DecodedPayload!.Length > 4);
    }

    private sealed class ThrowingTransport : IThermalPrinterTransport
    {
        public string TransportKind => "throwing";
        public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated adapter exception");
        public Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated transport failure");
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
        var b64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("SHIFT CLOSE").Cut().ToBytes());

        // 0. Print job before configuring a printer is rejected
        var uncfgJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"POS-01","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}"}""");
        Assert.Contains("\"code\":\"PRINTER_NOT_CONFIGURED\"", uncfgJson);

        // 0b. Configure an unpaired printer is rejected
        var unpairedJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"POS-01","printerAddress":"FF:FF:FF:FF:FF:FF","printerName":"Rogue","paperWidthMm":80}""");
        Assert.Contains("\"code\":\"PRINTER_NOT_PAIRED\"", unpairedJson);

        // 1. Discover paired devices on approved origin
        var discJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"ok\":true", discJson);
        Assert.Contains("Generic 80mm POS-80", discJson);

        // 2. Configure paired printer + status reflects config
        var cfgJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"POS-01","printerAddress":"AA:BB:CC:DD:EE:01","printerName":"Generic 80mm","paperWidthMm":80}""");
        Assert.Contains("\"configured\":true", cfgJson);

        var stJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"status","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"paperWidthMm\":80", stJson);

        // 2b. Print job targeting a different printer address than configured is rejected
        var mismatchJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"POS-01","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:02","paperWidthMm":80,"escPosBase64":"{{b64}}"}""");
        Assert.Contains("\"code\":\"PRINTER_MISMATCH\"", mismatchJson);

        // 3. Test print succeeds
        var tpJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"test-print","branchId":"{{branchId}}","terminalId":"POS-01","printerAddress":"AA:BB:CC:DD:EE:01","printerName":"Generic 80mm","paperWidthMm":80}""");
        Assert.Contains("\"status\":\"Delivered\"", tpJson);

        // 4. Print job encountering mid-write interruption surfaces Uncertain (ok:false)
        var jobJson = await bridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"POS-01","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}"}""");
        Assert.Contains("\"ok\":false", jobJson);
        Assert.Contains("\"status\":\"Uncertain\"", jobJson);

        // 5. Foreign origin rejected without touching transport
        var evilJson = await bridge.HandleAsync(approved, "https://evil.example/pos", branchId, "POS-01",
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"code\":\"ORIGIN_DENIED\"", evilJson);

        // 6. Unexpected transport exception returns structured fail-closed JSON envelope
        var errBridge = new ThermalPrintBridgeDispatcher(new ThrowingTransport());
        var errJson = await errBridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, "POS-01",
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"POS-01"}""");
        Assert.Contains("\"ok\":false", errJson);
        Assert.Contains("\"code\":\"BRIDGE_TRANSPORT_ERROR\"", errJson);
    }

    [Fact]
    public async Task WindowsRawPrinterTransport_EnumeratesSafely_AndFailsClosedOnMissingQueueAndUncPath()
    {
        var transport = new WindowsRawPrinterTransport();
        var discovered = await transport.DiscoverPairedAsync();
        Assert.NotNull(discovered);
        Assert.All(discovered, d => Assert.False(d.Address.StartsWith(@"\\", StringComparison.Ordinal)));

        var uncTarget = new ThermalPrinterTarget(@"\\remote-attacker\printer", "Remote", "WindowsQueue");
        var uncRes = await transport.SendEscPosAsync(uncTarget, new EscPosBuilder().Initialize().Line("TEST").Cut().ToBytes(), TimeSpan.FromSeconds(5));
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, uncRes.Status);
        Assert.Equal(OperatingSystem.IsWindows() ? "INVALID_PRINTER" : "UNSUPPORTED_OS", uncRes.ErrorCode);

        var target = new ThermalPrinterTarget("NonExistent_Cafe_Thermal_Queue_99999", "Missing", "WindowsQueue");
        var res = await transport.SendEscPosAsync(target, new EscPosBuilder().Initialize().Line("TEST").Cut().ToBytes(), TimeSpan.FromSeconds(5));
        Assert.Equal(ThermalPrintOutcomeStatus.Failed, res.Status);
        Assert.Equal(OperatingSystem.IsWindows() ? "CONNECT_FAILED" : "UNSUPPORTED_OS", res.ErrorCode);
    }

    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<HttpRequestMessage> Requests { get; } = new();

        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class PermissionDeniedTransport : IThermalPrinterTransport
    {
        public string TransportKind => "bluetooth-classic-spp";
        public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
            throw new ThermalPermissionDeniedException("Bluetooth connect permission is required to discover paired printers.");
        public Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "PERMISSION_DENIED", "Bluetooth permission denied.", 1, DateTimeOffset.UtcNow));
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string CreateSampleShiftClosePayloadJson(string branchName = "Makati Flagship", string registerLabel = "POS-01") =>
        JsonSerializer.Serialize(new
        {
            branchName,
            registerLabel,
            cashierName = "Maria Santos",
            openingBusinessDate = "2026-12-04",
            openedAt = "2026-12-04T08:00:00+08:00",
            closedAt = "2026-12-04T18:00:00+08:00",
            closingSequence = 17,
            grossSalesCentavos = 125000,
            discountsCentavos = 5000,
            refundsCentavos = 10000,
            netSalesCentavos = 110000,
            tenderBreakdown = new[]
            {
                new { channel = "CASH", confirmedCentavos = 70000, refundedCentavos = 0, netCentavos = 70000, tenderCount = 4 },
                new { channel = "GCASH", confirmedCentavos = 40000, refundedCentavos = 0, netCentavos = 40000, tenderCount = 2 }
            },
            openingFloatCentavos = 50000,
            totalCashTendersCentavos = 70000,
            cashRefundsCentavos = 10000,
            cashExpensesCentavos = 15000,
            cashDropCentavos = 0,
            expectedClosingCashCentavos = 95000,
            actualCountedCashCentavos = 94000,
            signedVarianceCentavos = -1000,
            paidOrderCount = 6,
            voidedPaidOrderCount = 0
        });

    private static object CreateServerJobRow(
        Guid jobId,
        string status,
        string documentKind = "ShiftClose",
        string? payloadJson = null,
        string? payloadSha256 = null,
        bool isReprint = false,
        int copyNumber = 0,
        string? reason = null,
        string? resolvedBy = null,
        DateTimeOffset? updatedAt = null)
    {
        var json = payloadJson ?? CreateSampleShiftClosePayloadJson();
        var sha = payloadSha256 ?? Sha256Hex(json);
        return new
        {
            jobId,
            status,
            documentKind,
            payloadJson = json,
            payloadSha256 = sha,
            isReprint,
            copyNumber,
            reason,
            resolvedBy,
            updatedAt = (updatedAt ?? DateTimeOffset.UtcNow).ToString("O")
        };
    }

    [Fact]
    public async Task HttpNativeAuthorityVerifier_EnforcesSessionDeviceCustodySupervisorFallbackAndJobStatus()
    {
        var origin = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var terminalId = Guid.NewGuid().ToString("D");
        var pendingJobId = Guid.NewGuid();
        var deliveredJobId = Guid.NewGuid();
        var uncertainJobId = Guid.NewGuid();
        var missingJobId = Guid.NewGuid();

        // 1. Missing cookie -> SESSION_UNVERIFIED
        var noCookieVerifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>(null), new MockHttpHandler(_ => JsonResponse(HttpStatusCode.OK, "{}")));
        var noCookieRes = await noCookieVerifier.VerifyAsync(origin, new("discover", branchId, terminalId));
        Assert.False(noCookieRes.Allowed);
        Assert.Equal("SESSION_UNVERIFIED", noCookieRes.Code);

        // 2. Session 401 -> SESSION_UNVERIFIED
        var unauthVerifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=expired"),
            new MockHttpHandler(_ => JsonResponse(HttpStatusCode.Unauthorized, "{}")));
        var unauthRes = await unauthVerifier.VerifyAsync(origin, new("discover", branchId, terminalId));
        Assert.False(unauthRes.Allowed);
        Assert.Equal("SESSION_UNVERIFIED", unauthRes.Code);

        // 3. Valid session + device custody match + job verification
        var custodyHandler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            Assert.True(req.Headers.TryGetValues("Cookie", out var cookies) && cookies.Contains("__Host-cafe-session=valid"));
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"username":"cashier1"}""");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current")
                return JsonResponse(HttpStatusCode.OK, $$"""{"terminalId":"{{terminalId}}"}""");
            if (path == $"/api/v1/qualification/branches/{branchId:D}/erp/thermal-print-jobs")
            {
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    CreateServerJobRow(pendingJobId, "Pending"),
                    CreateServerJobRow(deliveredJobId, "Delivered"),
                    CreateServerJobRow(uncertainJobId, "Uncertain")
                }));
            }
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });
        var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), custodyHandler);

        var okDiscover = await verifier.VerifyAsync(origin, new("discover", branchId, terminalId));
        Assert.True(okDiscover.Allowed);
        Assert.Equal("OK", okDiscover.Code);

        // Terminal mismatch -> TERMINAL_MISMATCH
        var mismatchRes = await verifier.VerifyAsync(origin, new("discover", branchId, Guid.NewGuid().ToString("D")));
        Assert.False(mismatchRes.Allowed);
        Assert.Equal("TERMINAL_MISMATCH", mismatchRes.Code);

        // Pending job -> Allowed, JobVerified, and authoritative ESC/POS bytes generated
        var pendingRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, pendingJobId, "AA:BB:CC:DD:EE:01"));
        Assert.True(pendingRes.Allowed);
        Assert.True(pendingRes.JobVerified);
        Assert.Equal("Pending", pendingRes.ServerJobStatus);
        Assert.NotNull(pendingRes.AuthoritativeEscPosBytes);
        Assert.Contains("Makati Flagship", Encoding.ASCII.GetString(pendingRes.AuthoritativeEscPosBytes!));

        // Delivered job -> DUPLICATE_JOB
        var dupRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, deliveredJobId, "AA:BB:CC:DD:EE:01"));
        Assert.False(dupRes.Allowed);
        Assert.Equal("DUPLICATE_JOB", dupRes.Code);

        // Uncertain job -> JOB_UNCERTAIN
        var uncRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, uncertainJobId, "AA:BB:CC:DD:EE:01"));
        Assert.False(uncRes.Allowed);
        Assert.Equal("JOB_UNCERTAIN", uncRes.Code);

        // Missing job -> JOB_UNVERIFIED
        var missingRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, missingJobId, "AA:BB:CC:DD:EE:01"));
        Assert.False(missingRes.Allowed);
        Assert.Equal("JOB_UNVERIFIED", missingRes.Code);

        // 4. Supervisor fallback via permissions when devices/current returns 403, plus business profile probe
        var supHandler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"username":"manager1"}""");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current")
                return JsonResponse(HttpStatusCode.Forbidden, "{}");
            if (path == $"/api/v1/platform/branches/{branchId:D}/permissions")
                return JsonResponse(HttpStatusCode.OK, """{"features":[{"feature":"sales","enabled":true,"available":true}],"permissions":[{"feature":"sales","action":"register.manage"}]}""");
            if (path == $"/api/v1/qualification/branches/{branchId:D}/erp/thermal-print-jobs")
                return JsonResponse(HttpStatusCode.NotFound, "{}");
            if (path == $"/api/v1/business/branches/{branchId:D}/erp/thermal-print-jobs")
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { CreateServerJobRow(pendingJobId, "Pending") }));
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });
        var supVerifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=mgr"), supHandler);
        var supRes = await supVerifier.VerifyAsync(origin, new("print-job", branchId, terminalId, pendingJobId, "AA:BB:CC:DD:EE:01"));
        Assert.True(supRes.Allowed);
        Assert.True(supRes.JobVerified);

        // Supervisor fallback denied when permission is missing
        var deniedHandler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/auth/session") return JsonResponse(HttpStatusCode.OK, "{}");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current") return JsonResponse(HttpStatusCode.NotFound, "{}");
            if (path == $"/api/v1/platform/branches/{branchId:D}/permissions")
                return JsonResponse(HttpStatusCode.OK, """{"features":[{"feature":"sales","enabled":true,"available":true}],"permissions":[{"feature":"sales","action":"menu.read"}]}""");
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });
        var deniedVerifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=cashier"), deniedHandler);
        var deniedRes = await deniedVerifier.VerifyAsync(origin, new("discover", branchId, terminalId));
        Assert.False(deniedRes.Allowed);
        Assert.Equal("AUTHORITY_DENIED", deniedRes.Code);
    }

    [Fact]
    public void ThermalPrintJobLedger_PreventsDuplicatesBlocksUncertainAllowsFailedRetryAndRecoversInFlightOnRestart()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cafe-ledger-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var ledgerPath = Path.Combine(tempDir, "ledger.json");

        try
        {
            var branchId = Guid.NewGuid();
            var terminalId = "POS-01";
            var deliveredJob = Guid.NewGuid();
            var failedJob = Guid.NewGuid();
            var uncertainJob = Guid.NewGuid();
            var crashedInFlightJob = Guid.NewGuid();

            var ledger1 = new ThermalPrintJobLedger(ledgerPath);

            // Delivered job cannot be retried
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, deliveredJob, out _, out _));
            ledger1.CompleteJob(branchId, terminalId, deliveredJob, ThermalPrintOutcomeStatus.Delivered, null);
            Assert.False(ledger1.TryBeginJob(branchId, terminalId, deliveredJob, out var dupCode, out _));
            Assert.Equal("DUPLICATE_JOB", dupCode);

            // Failed job CAN be retried
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, failedJob, out _, out _));
            ledger1.CompleteJob(branchId, terminalId, failedJob, ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED");
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, failedJob, out _, out _));
            ledger1.CompleteJob(branchId, terminalId, failedJob, ThermalPrintOutcomeStatus.Delivered, null);

            // Uncertain job is blocked and listed in pending uncertain jobs
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, uncertainJob, out _, out _));
            ledger1.CompleteJob(branchId, terminalId, uncertainJob, ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED");
            Assert.False(ledger1.TryBeginJob(branchId, terminalId, uncertainJob, out var uncCode, out _));
            Assert.Equal("JOB_UNCERTAIN", uncCode);

            // Simulate app crash while another job was InFlight
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, crashedInFlightJob, out _, out _));

            // Reload from disk (app restart recovery!) -> InFlight MUST become Uncertain and block blind retry
            var ledger2 = new ThermalPrintJobLedger(ledgerPath);
            var pendingUncertain = ledger2.GetPendingUncertainJobIds(branchId, terminalId);
            Assert.Contains(uncertainJob, pendingUncertain);
            Assert.Contains(crashedInFlightJob, pendingUncertain);

            Assert.False(ledger2.TryBeginJob(branchId, terminalId, crashedInFlightJob, out var crashCode, out var crashMsg));
            Assert.Equal("JOB_UNCERTAIN", crashCode);
            Assert.Contains("restarted", crashMsg, StringComparison.OrdinalIgnoreCase);

            // Delivered job remains blocked across restarts
            Assert.False(ledger2.TryBeginJob(branchId, terminalId, deliveredJob, out var dupAfterRestart, out _));
            Assert.Equal("DUPLICATE_JOB", dupAfterRestart);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ThermalPrintBridgeDispatcher_EnforcesAuthorityLedgerPermissionDeniedAndAuditedReprint()
    {
        var approved = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var terminalId = Guid.NewGuid().ToString("D");
        var job1 = Guid.NewGuid();
        var job2Reprint = Guid.NewGuid();
        var forgedCallerB64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("FORGED CALLER BYTES").Cut().ToBytes());

        // 1. ThermalPermissionDeniedException maps to PERMISSION_DENIED with safeToRetry=true & requestId echo
        var permBridge = new ThermalPrintBridgeDispatcher(new PermissionDeniedTransport());
        var permJson = await permBridge.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"{{terminalId}}","requestId":"req-perm-1"}""");
        using (var doc = JsonDocument.Parse(permJson))
        {
            var root = doc.RootElement;
            Assert.False(root.GetProperty("ok").GetBoolean());
            Assert.Equal("req-perm-1", root.GetProperty("requestId").GetString());
            Assert.Equal("PERMISSION_DENIED", root.GetProperty("code").GetString());
            Assert.Equal("Failed", root.GetProperty("outcome").GetString());
            Assert.True(root.GetProperty("safeToRetry").GetBoolean());
            Assert.False(root.GetProperty("requiresPhysicalVerification").GetBoolean());
        }

        // 2. Authority verifier + ledger + audited reprint flow
        var allowServer = true;
        var deliveredIds = new HashSet<Guid>();
        var handler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (!allowServer && path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.Unauthorized, "{}");
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"username":"cashier1"}""");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current")
                return JsonResponse(HttpStatusCode.OK, $$"""{"terminalId":"{{terminalId}}"}""");
            if (path == $"/api/v1/qualification/branches/{branchId:D}/erp/thermal-print-jobs")
            {
                var s1 = deliveredIds.Contains(job1) ? "Delivered" : "Pending";
                var s2 = deliveredIds.Contains(job2Reprint) ? "Delivered" : "Pending";
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    CreateServerJobRow(job1, s1),
                    CreateServerJobRow(job2Reprint, s2, isReprint: true, copyNumber: 1, reason: "Paper jam")
                }));
            }
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });

        var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), handler);
        var ledger = new ThermalPrintJobLedger();
        var transport = new FakeTransport(
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Printer sleeping", 1, DateTimeOffset.UtcNow),
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Still sleeping", 1, DateTimeOffset.UtcNow),
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, "Printed job1", 1, DateTimeOffset.UtcNow),
            new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, "Printed reprint", 1, DateTimeOffset.UtcNow));

        var dispatcher = new ThermalPrintBridgeDispatcher(transport, verifier, ledger);

        // Configure printer
        var cfgJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"{{terminalId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"requestId":"req-cfg"}""");
        Assert.Contains("\"ok\":true", cfgJson);

        // Status reflects authorityVerified=true and empty pendingUncertainJobIds
        var stJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"status","branchId":"{{branchId}}","terminalId":"{{terminalId}}","requestId":"req-st"}""");
        using (var stDoc = JsonDocument.Parse(stJson))
        {
            Assert.True(stDoc.RootElement.GetProperty("authorityVerified").GetBoolean());
            Assert.Equal("req-st", stDoc.RootElement.GetProperty("requestId").GetString());
            Assert.Equal(0, stDoc.RootElement.GetProperty("pendingUncertainJobIds").GetArrayLength());
        }

        // First print attempt fails pre-write (CONNECT_FAILED) -> safeToRetry=true, requiresPhysicalVerification=false
        var failJobJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{job1}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{forgedCallerB64}}","requestId":"req-j1-a"}""");
        using (var doc = JsonDocument.Parse(failJobJson))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("req-j1-a", doc.RootElement.GetProperty("requestId").GetString());
            Assert.Equal("CONNECT_FAILED", doc.RootElement.GetProperty("code").GetString());
            Assert.True(doc.RootElement.GetProperty("safeToRetry").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("requiresPhysicalVerification").GetBoolean());
        }

        // Retry same job1 after printer wakes up -> Delivered with AUTHORITATIVE server-rendered bytes (not forged caller bytes)!
        var okJobJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{job1}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"requestId":"req-j1-b"}""");
        using (var doc = JsonDocument.Parse(okJobJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Delivered", doc.RootElement.GetProperty("outcome").GetString());
            Assert.False(doc.RootElement.GetProperty("safeToRetry").GetBoolean());
        }
        var printedAscii = Encoding.ASCII.GetString(transport.SentPayloads[^1]);
        Assert.Contains("Makati Flagship", printedAscii);
        Assert.DoesNotContain("FORGED CALLER BYTES", printedAscii);

        // Re-sending same job1 is blocked as DUPLICATE_JOB without touching transport (SentPayloads stays 3: 2 failed attempts + 1 delivered)
        var dupJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{job1}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{forgedCallerB64}}","requestId":"req-j1-dup"}""");
        using (var doc = JsonDocument.Parse(dupJson))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("DUPLICATE_JOB", doc.RootElement.GetProperty("code").GetString());
            Assert.False(doc.RootElement.GetProperty("safeToRetry").GetBoolean());
        }
        Assert.Equal(3, transport.SentPayloads.Count);

        // Audited reprint with NEW jobId succeeds
        deliveredIds.Add(job1);
        var reprintJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{job2Reprint}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{forgedCallerB64}}","isReprint":true,"copyNumber":1,"requestId":"req-reprint"}""");
        using (var doc = JsonDocument.Parse(reprintJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("req-reprint", doc.RootElement.GetProperty("requestId").GetString());
            Assert.Equal("Delivered", doc.RootElement.GetProperty("outcome").GetString());
        }
        Assert.Equal(4, transport.SentPayloads.Count);
        Assert.Contains("COPY / REPRINT #1", Encoding.ASCII.GetString(transport.SentPayloads[^1]));

        // Revoked session -> SESSION_UNVERIFIED before touching transport
        allowServer = false;
        var revokedJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"discover","branchId":"{{branchId}}","terminalId":"{{terminalId}}","requestId":"req-revoked"}""");
        using (var doc = JsonDocument.Parse(revokedJson))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("SESSION_UNVERIFIED", doc.RootElement.GetProperty("code").GetString());
            Assert.Equal("req-revoked", doc.RootElement.GetProperty("requestId").GetString());
        }
    }

    [Fact]
    public async Task HttpNativeAuthorityVerifier_EnforcesApiProfileMappingPaginationAndAuthoritativePayloads()
    {
        var origin = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var terminalId = Guid.NewGuid().ToString("D");
        var page2JobId = Guid.NewGuid();
        var submittedJobId = Guid.NewGuid();
        var failedJobId = Guid.NewGuid();
        var cancelledJobId = Guid.NewGuid();
        var tamperedShaJobId = Guid.NewGuid();
        var unknownKindJobId = Guid.NewGuid();
        var testPrintJobId = Guid.NewGuid();
        var customerReceiptJobId = Guid.NewGuid();

        var testPayloadJson = JsonSerializer.Serialize(new
        {
            branchName = "BGC Roastery",
            terminalId,
            paperWidthMm = 58,
            testedAt = DateTimeOffset.UtcNow
        });
        var customerPayloadJson = JsonSerializer.Serialize(new CustomerReceiptPrintPayload(
            BranchName: "BGC Roastery",
            OrderReference: "ORD-9001",
            CashierName: "Ana",
            RecordedAt: DateTimeOffset.UtcNow,
            Lines: [new("Flat White", 1, 18000)],
            SubtotalCentavos: 18000,
            DiscountCentavos: 0,
            TotalCentavos: 18000,
            Tenders: [new("CASH", 20000, 1)],
            ChangeCentavos: 2000));

        var probedPaths = new List<string>();
        var handler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"username":"cashier1"}""");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current")
                return JsonResponse(HttpStatusCode.OK, $$"""{"terminalId":"{{terminalId}}"}""");
            if (path == "/api/v1/platform/branches")
                return JsonResponse(HttpStatusCode.OK, $$"""[{"branchId":"{{branchId:D}}","name":"BGC Roastery"}]""");

            probedPaths.Add(path + query);

            if (path == $"/api/v1/business/branches/{branchId:D}/erp/thermal-print-jobs")
            {
                if (query.Contains("offset=0", StringComparison.Ordinal))
                {
                    var page1 = Enumerable.Range(0, 100)
                        .Select(_ => CreateServerJobRow(Guid.NewGuid(), "Delivered"))
                        .ToList();
                    return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(page1));
                }
                if (query.Contains("offset=100", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                    {
                        CreateServerJobRow(page2JobId, "Pending"),
                        CreateServerJobRow(submittedJobId, "Submitted"),
                        CreateServerJobRow(failedJobId, "Failed"),
                        CreateServerJobRow(cancelledJobId, "Cancelled"),
                        CreateServerJobRow(tamperedShaJobId, "Pending", payloadSha256: "0000000000000000000000000000000000000000000000000000000000000000"),
                        CreateServerJobRow(unknownKindJobId, "Pending", documentKind: "ArbitraryJsBytes"),
                        CreateServerJobRow(testPrintJobId, "Pending", documentKind: "TestPrint", payloadJson: testPayloadJson),
                        CreateServerJobRow(customerReceiptJobId, "Pending", documentKind: "CustomerReceipt", payloadJson: customerPayloadJson)
                    }));
                }
            }

            if (path == $"/api/v1/qualification/branches/{branchId:D}/erp/thermal-print-jobs")
            {
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    CreateServerJobRow(page2JobId, "Pending")
                }));
            }

            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });

        var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), handler);

        // C1: "restricted" or unknown apiProfile -> immediately AUTHORITY_DENIED without probing thermal-print-jobs
        probedPaths.Clear();
        var restrictedRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, page2JobId, ApiProfile: "restricted"));
        Assert.False(restrictedRes.Allowed);
        Assert.Equal("AUTHORITY_DENIED", restrictedRes.Code);
        Assert.Empty(probedPaths);

        var unknownProfileRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, page2JobId, ApiProfile: "staging-invalid"));
        Assert.False(unknownProfileRes.Allowed);
        Assert.Equal("AUTHORITY_DENIED", unknownProfileRes.Code);
        Assert.Empty(probedPaths);

        // C1: "operational" -> probes /business/ ONLY (and M1 finds job on page 2!)
        probedPaths.Clear();
        var operationalRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, page2JobId, ApiProfile: "operational"));
        Assert.True(operationalRes.Allowed);
        Assert.Equal(2, probedPaths.Count);
        Assert.All(probedPaths, p => Assert.StartsWith($"/api/v1/business/branches/{branchId:D}/erp/thermal-print-jobs", p));
        Assert.Contains("offset=100", probedPaths[1]);

        // C1: "qualification" -> probes /qualification/ ONLY
        probedPaths.Clear();
        var qualRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, page2JobId, ApiProfile: "qualification"));
        Assert.True(qualRes.Allowed);
        Assert.Single(probedPaths);
        Assert.StartsWith($"/api/v1/qualification/branches/{branchId:D}/erp/thermal-print-jobs", probedPaths[0]);

        // Non-GUID terminalId rejected with TERMINAL_MISMATCH before querying thermal-print-jobs
        probedPaths.Clear();
        var nonGuidHandler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/auth/session") return JsonResponse(HttpStatusCode.OK, "{}");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current") return JsonResponse(HttpStatusCode.OK, """{"terminalId":"POS-01"}""");
            probedPaths.Add(path);
            return JsonResponse(HttpStatusCode.OK, "[]");
        });
        var nonGuidVerifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), nonGuidHandler);
        var nonGuidRes = await nonGuidVerifier.VerifyAsync(origin, new("print-job", branchId, "POS-01", page2JobId));
        Assert.False(nonGuidRes.Allowed);
        Assert.Equal("TERMINAL_MISMATCH", nonGuidRes.Code);
        Assert.Empty(probedPaths);

        // C2: Strict Pending allowlist & SHA256/documentKind verification
        var subRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, submittedJobId, ApiProfile: "business"));
        Assert.False(subRes.Allowed);
        Assert.Equal("JOB_UNCERTAIN", subRes.Code);

        var failRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, failedJobId, ApiProfile: "business"));
        Assert.False(failRes.Allowed);
        Assert.Equal("JOB_NOT_PENDING", failRes.Code);

        var cancelRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, cancelledJobId, ApiProfile: "business"));
        Assert.False(cancelRes.Allowed);
        Assert.Equal("DUPLICATE_JOB", cancelRes.Code);

        var shaMismatchRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, tamperedShaJobId, ApiProfile: "business"));
        Assert.False(shaMismatchRes.Allowed);
        Assert.Equal("JOB_UNVERIFIED", shaMismatchRes.Code);

        var unknownKindRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, unknownKindJobId, ApiProfile: "business"));
        Assert.False(unknownKindRes.Allowed);
        Assert.Equal("JOB_UNVERIFIED", unknownKindRes.Code);

        // TestPrint and CustomerReceipt render natively
        var tpJobRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, testPrintJobId, PrinterName: "BT-58", PaperWidthMm: 58, ApiProfile: "business"));
        Assert.True(tpJobRes.Allowed);
        Assert.Contains("THERMAL PRINTER TEST", Encoding.ASCII.GetString(tpJobRes.AuthoritativeEscPosBytes!));
        Assert.Contains("BGC Roastery", Encoding.ASCII.GetString(tpJobRes.AuthoritativeEscPosBytes!));

        var custJobRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, customerReceiptJobId, ApiProfile: "business"));
        Assert.True(custJobRes.Allowed);
        Assert.Contains("ORD-9001", Encoding.ASCII.GetString(custJobRes.AuthoritativeEscPosBytes!));

        // L1: test-print resolves VerifiedBranchName when platform/branches provides it
        var tpAuthRes = await verifier.VerifyAsync(origin, new("test-print", branchId, terminalId, PrinterAddress: "AA:BB:CC:DD:EE:01"));
        Assert.True(tpAuthRes.Allowed);
        Assert.Equal("BGC Roastery", tpAuthRes.VerifiedBranchName);
    }

    [Fact]
    public async Task SupervisorActionGating_And_BranchTerminalConfigIsolation_Enforced()
    {
        var origin = new Uri("https://pos.cafe.internal/");
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();
        var term1 = Guid.NewGuid().ToString("D");
        var term2 = Guid.NewGuid().ToString("D");
        var jobId = Guid.NewGuid();

        string currentPermAction = "approve-close";
        var handler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"username":"supervisor1"}""");
            if (path.EndsWith("/devices/current", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.Forbidden, "{}");
            if (path.EndsWith("/permissions", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, $$"""{"features":[{"feature":"sales","enabled":true,"available":true}],"permissions":[{"feature":"sales","action":"{{currentPermAction}}"}]}""");
            if (path.EndsWith("/erp/thermal-print-jobs", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { CreateServerJobRow(jobId, "Pending") }));
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });

        var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=sup"), handler);

        // H3: approve-close denied on configure & test-print, allowed on print-job, status, discover
        Assert.Equal("AUTHORITY_DENIED", (await verifier.VerifyAsync(origin, new("configure", branchA, term1, PrinterAddress: "AA:BB:CC:DD:EE:01"))).Code);
        Assert.Equal("AUTHORITY_DENIED", (await verifier.VerifyAsync(origin, new("test-print", branchA, term1, PrinterAddress: "AA:BB:CC:DD:EE:01"))).Code);
        Assert.True((await verifier.VerifyAsync(origin, new("discover", branchA, term1))).Allowed);
        Assert.True((await verifier.VerifyAsync(origin, new("status", branchA, term1))).Allowed);
        Assert.True((await verifier.VerifyAsync(origin, new("print-job", branchA, term1, jobId))).Allowed);

        // H3: sales:close allowed on status/discover ONLY, denied on print-job/configure/test-print
        currentPermAction = "close";
        Assert.True((await verifier.VerifyAsync(origin, new("status", branchA, term1))).Allowed);
        Assert.True((await verifier.VerifyAsync(origin, new("discover", branchA, term1))).Allowed);
        Assert.Equal("AUTHORITY_DENIED", (await verifier.VerifyAsync(origin, new("print-job", branchA, term1, jobId))).Code);
        Assert.Equal("AUTHORITY_DENIED", (await verifier.VerifyAsync(origin, new("configure", branchA, term1, PrinterAddress: "AA:BB:CC:DD:EE:01"))).Code);

        // H3: register.manage allowed on configure & test-print
        currentPermAction = "register.manage";
        Assert.True((await verifier.VerifyAsync(origin, new("configure", branchA, term1, PrinterAddress: "AA:BB:CC:DD:EE:01"))).Allowed);
        Assert.True((await verifier.VerifyAsync(origin, new("test-print", branchA, term1, PrinterAddress: "AA:BB:CC:DD:EE:01"))).Allowed);

        // Dispatcher branch/terminal scoping + ClearConfiguration()
        var transport = new FakeTransport();
        var dispatcher = new ThermalPrintBridgeDispatcher(transport);
        var b64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("TEST").Cut().ToBytes());

        var cfgRes = await dispatcher.HandleAsync(origin, "https://pos.cafe.internal/pos", branchA, term1,
            $$"""{"action":"configure","branchId":"{{branchA}}","terminalId":"{{term1}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80}""");
        Assert.Contains("\"configured\":true", cfgRes);

        // Different terminal or branch does NOT see term1's config
        var otherTermStatus = await dispatcher.HandleAsync(origin, "https://pos.cafe.internal/pos", branchA, term2,
            $$"""{"action":"status","branchId":"{{branchA}}","terminalId":"{{term2}}"}""");
        Assert.Contains("\"configured\":false", otherTermStatus);

        var otherBranchPrint = await dispatcher.HandleAsync(origin, "https://pos.cafe.internal/pos", branchB, term1,
            $$"""{"action":"print-job","branchId":"{{branchB}}","terminalId":"{{term1}}","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}"}""");
        Assert.Contains("\"code\":\"PRINTER_NOT_CONFIGURED\"", otherBranchPrint);

        // ClearConfiguration clears _configured
        dispatcher.ClearConfiguration();
        var afterClearStatus = await dispatcher.HandleAsync(origin, "https://pos.cafe.internal/pos", branchA, term1,
            $$"""{"action":"status","branchId":"{{branchA}}","terminalId":"{{term1}}"}""");
        Assert.Contains("\"configured\":false", afterClearStatus);
    }

    private sealed class CancellingTransport(CancellationTokenSource ctsToCancel) : IThermalPrinterTransport
    {
        public string TransportKind => "cancelling";
        public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>([new("AA:BB:CC:DD:EE:01", "POS-80", TransportKind, true)]);

        public Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default)
        {
            ctsToCancel.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, "OK", 1, DateTimeOffset.UtcNow));
        }
    }

    [Fact]
    public async Task Ledger_And_Dispatcher_HandleServerResolvedUncertainRetry_CorruptQuarantine_Pruning_And_CancelledMidWrite()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cafe-ledger-h4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var corruptPath = Path.Combine(tempDir, "corrupt-ledger.json");
        var prunePath = Path.Combine(tempDir, "prune-ledger.json");

        try
        {
            // 1. Corrupt ledger file is quarantined without crashing
            await File.WriteAllTextAsync(corruptPath, "{ this is not valid json !!!");
            var recoveredLedger = new ThermalPrintJobLedger(corruptPath);
            Assert.True(recoveredLedger.WasCorrupted);
            Assert.False(File.Exists(corruptPath));
            Assert.Single(Directory.GetFiles(tempDir, "corrupt-ledger.json.corrupt-*"));

            // 2. L4: Pruning removes Delivered/Failed older than 14 days while keeping all Uncertain/InFlight
            var oldDeliveredId = Guid.NewGuid();
            var recentDeliveredId = Guid.NewGuid();
            var oldUncertainId = Guid.NewGuid();
            var branchId = Guid.NewGuid();
            var terminalId = Guid.NewGuid().ToString("D");
            var seedRecords = new[]
            {
                new LocalPrintJobRecord(branchId, terminalId, oldDeliveredId, LocalPrintJobState.Delivered, 1, DateTimeOffset.UtcNow.AddDays(-20), null),
                new LocalPrintJobRecord(branchId, terminalId, recentDeliveredId, LocalPrintJobState.Delivered, 1, DateTimeOffset.UtcNow.AddDays(-2), null),
                new LocalPrintJobRecord(branchId, terminalId, oldUncertainId, LocalPrintJobState.Uncertain, 1, DateTimeOffset.UtcNow.AddDays(-30), "Old uncertain")
            };
            await File.WriteAllTextAsync(prunePath, JsonSerializer.Serialize(seedRecords));
            var pruneLedger = new ThermalPrintJobLedger(prunePath);
            var triggerNewJob = Guid.NewGuid();
            Assert.True(pruneLedger.TryBeginJob(branchId, terminalId, triggerNewJob, out _, out _));
            pruneLedger.CompleteJob(branchId, terminalId, triggerNewJob, ThermalPrintOutcomeStatus.Delivered, null);

            var persistedJson = await File.ReadAllTextAsync(prunePath);
            Assert.DoesNotContain(oldDeliveredId.ToString("D"), persistedJson);
            Assert.Contains(recentDeliveredId.ToString("D"), persistedJson);
            Assert.Contains(oldUncertainId.ToString("D"), persistedJson);

            // 3. H4: Uncertain job unblocked ONLY after server-verified resolvedBy + newer updatedAt + Pending
            var uncertainJob = Guid.NewGuid();
            var initialServerTime = DateTimeOffset.UtcNow;
            var ledger = new ThermalPrintJobLedger();
            Assert.True(ledger.TryBeginJob(branchId, terminalId, uncertainJob, out _, out _, serverUpdatedAtUtc: initialServerTime));
            ledger.CompleteJob(branchId, terminalId, uncertainJob, ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED");

            // Stale timestamp or non-resolved retry stays blocked
            Assert.False(ledger.TryBeginJob(branchId, terminalId, uncertainJob, out var code1, out _, serverResolvedRetry: false, serverUpdatedAtUtc: DateTimeOffset.UtcNow.AddMinutes(1)));
            Assert.Equal("JOB_UNCERTAIN", code1);
            Assert.False(ledger.TryBeginJob(branchId, terminalId, uncertainJob, out var code2, out _, serverResolvedRetry: true, serverUpdatedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-5)));
            Assert.Equal("JOB_UNCERTAIN", code2);

            // Server resolved with newer updatedAt unblocks and transitions to InFlight -> Delivered
            var futureResolutionTime = DateTimeOffset.UtcNow.AddMinutes(5);
            var handler = new MockHttpHandler(req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/api/v1/auth/session") return JsonResponse(HttpStatusCode.OK, "{}");
                if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current") return JsonResponse(HttpStatusCode.OK, $$"""{"terminalId":"{{terminalId}}"}""");
                if (path == $"/api/v1/business/branches/{branchId:D}/erp/thermal-print-jobs")
                {
                    return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                    {
                        CreateServerJobRow(uncertainJob, "Pending", resolvedBy: Guid.NewGuid().ToString("D"), updatedAt: futureResolutionTime)
                    }));
                }
                return JsonResponse(HttpStatusCode.NotFound, "{}");
            });
            var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), handler);
            var transport = new FakeTransport();
            var dispatcher = new ThermalPrintBridgeDispatcher(transport, verifier, ledger);

            await dispatcher.HandleAsync(new Uri("https://pos.cafe.internal/"), "https://pos.cafe.internal/pos", branchId, terminalId,
                $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"{{terminalId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80}""");
            var dummyB64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("DUMMY").Cut().ToBytes());
            var resolvedRes = await dispatcher.HandleAsync(new Uri("https://pos.cafe.internal/"), "https://pos.cafe.internal/pos", branchId, terminalId,
                $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{uncertainJob}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{dummyB64}}"}""");
            Assert.Contains("\"ok\":true", resolvedRes);
            Assert.Contains("\"outcome\":\"Delivered\"", resolvedRes);

            // 4. H4: Cancelled mid-write returns Uncertain + requiresPhysicalVerification=true + safeToRetry=false
            using var cts = new CancellationTokenSource();
            var cancelDispatcher = new ThermalPrintBridgeDispatcher(new CancellingTransport(cts), ledger: ledger);
            var cancelJobId = Guid.NewGuid();
            await cancelDispatcher.HandleAsync(new Uri("https://pos.cafe.internal/"), "https://pos.cafe.internal/pos", branchId, terminalId,
                $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"{{terminalId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80}""");
            var cancelResJson = await cancelDispatcher.HandleAsync(new Uri("https://pos.cafe.internal/"), "https://pos.cafe.internal/pos", branchId, terminalId,
                $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{cancelJobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{dummyB64}}","requestId":"req-cancel"}""",
                cts.Token);
            using (var doc = JsonDocument.Parse(cancelResJson))
            {
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("CANCELLED", doc.RootElement.GetProperty("code").GetString());
                Assert.Equal("Uncertain", doc.RootElement.GetProperty("outcome").GetString());
                Assert.True(doc.RootElement.GetProperty("requiresPhysicalVerification").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("safeToRetry").GetBoolean());
            }
            Assert.Contains(cancelJobId, ledger.GetPendingUncertainJobIds(branchId, terminalId));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Ledger_ServerClockBaseline_HandlesDeviceClockSkewAndPostCrashRecovery()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cafe-ledger-skew-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var ledgerPath = Path.Combine(tempDir, "ledger.json");

        try
        {
            var branchId = Guid.NewGuid();
            var terminalId = "POS-01";

            // 1. Device clock ahead of server clock / post-crash recovery overwriting UpdatedAtUtc with UtcNow:
            //    BaselineServerUpdatedAtUtc is preserved across CompleteJob and LoadLocked(), so a newer server timestamp still allows retry.
            var aheadJobId = Guid.NewGuid();
            var serverBaselinePast = DateTimeOffset.UtcNow.AddHours(-2);
            var serverResolvedPast = serverBaselinePast.AddMinutes(5); // Still < device UtcNow!

            var ledger1 = new ThermalPrintJobLedger(ledgerPath);
            Assert.True(ledger1.TryBeginJob(branchId, terminalId, aheadJobId, out _, out _, serverUpdatedAtUtc: serverBaselinePast));

            // Simulate crash while InFlight -> LoadLocked() overwrites UpdatedAtUtc with DateTimeOffset.UtcNow, preserving BaselineServerUpdatedAtUtc
            var ledger2 = new ThermalPrintJobLedger(ledgerPath);

            // Unresolved or same-timestamp server retry stays blocked
            Assert.False(ledger2.TryBeginJob(branchId, terminalId, aheadJobId, out var unresolvedCode, out _, serverResolvedRetry: false, serverUpdatedAtUtc: serverResolvedPast));
            Assert.Equal("JOB_UNCERTAIN", unresolvedCode);
            Assert.False(ledger2.TryBeginJob(branchId, terminalId, aheadJobId, out var sameTimeCode, out _, serverResolvedRetry: true, serverUpdatedAtUtc: serverBaselinePast));
            Assert.Equal("JOB_UNCERTAIN", sameTimeCode);

            // Server resolved with timestamp strictly newer than BaselineServerUpdatedAtUtc unblocks despite device clock being ahead
            Assert.True(ledger2.TryBeginJob(branchId, terminalId, aheadJobId, out _, out _, serverResolvedRetry: true, serverUpdatedAtUtc: serverResolvedPast));
            ledger2.CompleteJob(branchId, terminalId, aheadJobId, ThermalPrintOutcomeStatus.Delivered, null);

            // 2. Device clock behind server clock:
            //    Server timestamps are ahead of device UtcNow, so stale/equal serverUpdatedAtUtc <= BaselineServerUpdatedAtUtc MUST remain blocked!
            var behindJobId = Guid.NewGuid();
            var serverAttempt2Time = DateTimeOffset.UtcNow.AddHours(2);
            Assert.True(ledger2.TryBeginJob(branchId, terminalId, behindJobId, out _, out _, serverUpdatedAtUtc: serverAttempt2Time));
            ledger2.CompleteJob(branchId, terminalId, behindJobId, ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED");

            Assert.False(ledger2.TryBeginJob(branchId, terminalId, behindJobId, out var staleCode, out _, serverResolvedRetry: true, serverUpdatedAtUtc: serverAttempt2Time));
            Assert.Equal("JOB_UNCERTAIN", staleCode);
            Assert.False(ledger2.TryBeginJob(branchId, terminalId, behindJobId, out var olderCode, out _, serverResolvedRetry: true, serverUpdatedAtUtc: serverAttempt2Time.AddMinutes(-1)));
            Assert.Equal("JOB_UNCERTAIN", olderCode);

            // Only strictly newer server resolution timestamp unblocks
            Assert.True(ledger2.TryBeginJob(branchId, terminalId, behindJobId, out _, out _, serverResolvedRetry: true, serverUpdatedAtUtc: serverAttempt2Time.AddSeconds(1)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class SendThrowingTransport : IThermalPrinterTransport
    {
        public string TransportKind => "send-throwing";
        public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>([new("AA:BB:CC:DD:EE:01", "POS-80", TransportKind, true)]);

        public Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated mid-write transport exception");
    }

    [Fact]
    public async Task Dispatcher_ThrowingTransportOnPrintJob_ReturnsUncertain_AndPreDispatchCancelDoesNotMarkUncertain()
    {
        var approved = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var terminalId = "POS-01";
        var ledger = new ThermalPrintJobLedger();
        var dispatcher = new ThermalPrintBridgeDispatcher(new SendThrowingTransport(), ledger: ledger);
        var b64 = Convert.ToBase64String(new EscPosBuilder().Initialize().Line("RECEIPT").Cut().ToBytes());

        await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"configure","branchId":"{{branchId}}","terminalId":"{{terminalId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80}""");

        // Pre-dispatch cancellation must NOT mark the job Uncertain in the ledger
        var preCancelJobId = Guid.NewGuid();
        using var preCts = new CancellationTokenSource();
        preCts.Cancel();
        var preCancelJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{preCancelJobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}","requestId":"req-precancel"}""",
            preCts.Token);
        using (var doc = JsonDocument.Parse(preCancelJson))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("CANCELLED", doc.RootElement.GetProperty("code").GetString());
            Assert.Equal("Failed", doc.RootElement.GetProperty("outcome").GetString());
            Assert.False(doc.RootElement.GetProperty("requiresPhysicalVerification").GetBoolean());
        }
        Assert.DoesNotContain(preCancelJobId, ledger.GetPendingUncertainJobIds(branchId, terminalId));

        // ThrowingTransport on print-job returns Uncertain + WRITE_INTERRUPTED + requiresPhysicalVerification=true + safeToRetry=false
        var jobId = Guid.NewGuid();
        var resJson = await dispatcher.HandleAsync(approved, "https://pos.cafe.internal/pos", branchId, terminalId,
            $$"""{"action":"print-job","branchId":"{{branchId}}","terminalId":"{{terminalId}}","jobId":"{{jobId}}","printerAddress":"AA:BB:CC:DD:EE:01","paperWidthMm":80,"escPosBase64":"{{b64}}","requestId":"req-throw"}""");
        using (var doc = JsonDocument.Parse(resJson))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("WRITE_INTERRUPTED", doc.RootElement.GetProperty("code").GetString());
            Assert.Equal("Uncertain", doc.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("Uncertain", doc.RootElement.GetProperty("status").GetString());
            Assert.True(doc.RootElement.GetProperty("requiresPhysicalVerification").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("safeToRetry").GetBoolean());
        }
        Assert.Contains(jobId, ledger.GetPendingUncertainJobIds(branchId, terminalId));
    }

    [Fact]
    public async Task HttpNativeAuthorityVerifier_RendersBackendCustomerReceiptAndKitchenTicketEnvelopes()
    {
        var origin = new Uri("https://pos.cafe.internal/");
        var branchId = Guid.NewGuid();
        var terminalGuid = Guid.NewGuid();
        var terminalId = terminalGuid.ToString("D");
        var saleId = Guid.NewGuid();
        var customerJobId = Guid.NewGuid();
        var kitchenJobId = Guid.NewGuid();

        var backendCustomerJson = JsonSerializer.Serialize(new
        {
            classification = "INTERNAL NON-FISCAL CUSTOMER RECEIPT",
            documentKind = "CustomerReceipt",
            branchName = "Cafe Yza Main",
            saleId,
            orderState = "Fulfilled",
            cashierName = "Maria Santos",
            confirmedAt = DateTimeOffset.UtcNow,
            isReprint = false,
            copyNumber = 0,
            bill = new
            {
                total = 28500L,
                lines = new[]
                {
                    new { description = "Iced Spanish Latte 16oz", quantity = 2, totalCentavos = 30000L }
                }
            },
            tenders = new[]
            {
                new { channel = "CASH", appliedCentavos = 28500L, state = "Confirmed" }
            },
            reason = "Customer copy"
        });

        var backendKitchenJson = JsonSerializer.Serialize(new
        {
            classification = "INTERNAL KITCHEN ORDER TICKET — NON-FISCAL",
            documentKind = "KitchenTicket",
            branchName = "Cafe Yza Main",
            saleId,
            orderState = "Confirmed",
            station = "BAR",
            confirmedAt = DateTimeOffset.UtcNow,
            isReprint = false,
            copyNumber = 0,
            items = new[]
            {
                new { station = "BAR", description = "Iced Spanish Latte 16oz", quantity = 2 }
            },
            reason = "Bar station ticket"
        });

        var handler = new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/auth/session")
                return JsonResponse(HttpStatusCode.OK, """{"actorId":"11111111-1111-4111-8111-111111111111"}""");
            if (path == $"/api/v1/platform/branches/{branchId:D}/devices/current")
                return JsonResponse(HttpStatusCode.OK, $$"""{"terminalId":"{{terminalId}}","deviceId":"{{Guid.NewGuid():D}}"}""");
            if (path == $"/api/v1/business/branches/{branchId:D}/erp/thermal-print-jobs")
            {
                return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    CreateServerJobRow(customerJobId, "Pending", documentKind: "CustomerReceipt", payloadJson: backendCustomerJson),
                    CreateServerJobRow(kitchenJobId, "Pending", documentKind: "KitchenTicket", payloadJson: backendKitchenJson)
                }));
            }
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        });

        var verifier = new HttpNativeAuthorityVerifier(_ => Task.FromResult<string?>("__Host-cafe-session=valid"), handler);

        var customerRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, customerJobId, ApiProfile: "operational"));
        Assert.True(customerRes.Allowed, customerRes.Message);
        Assert.NotNull(customerRes.AuthoritativeEscPosBytes);
        var customerText = System.Text.Encoding.ASCII.GetString(customerRes.AuthoritativeEscPosBytes!);
        Assert.Contains("Cafe Yza Main", customerText);
        Assert.Contains("Iced Spanish Latte 16oz", customerText);
        Assert.Contains("PHP 285.00", customerText);

        var kitchenRes = await verifier.VerifyAsync(origin, new("print-job", branchId, terminalId, kitchenJobId, ApiProfile: "operational"));
        Assert.True(kitchenRes.Allowed, kitchenRes.Message);
        Assert.NotNull(kitchenRes.AuthoritativeEscPosBytes);
        var kitchenText = System.Text.Encoding.ASCII.GetString(kitchenRes.AuthoritativeEscPosBytes!);
        Assert.Contains("KITCHEN ORDER TICKET", kitchenText);
        Assert.Contains("2x Iced Spanish Latte 16oz", kitchenText);
        Assert.Contains("STATION: BAR", kitchenText);
    }
}
