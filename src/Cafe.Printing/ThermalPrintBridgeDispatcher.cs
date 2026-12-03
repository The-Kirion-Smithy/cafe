using System.Text.Json;

namespace Cafe.Printing;

/// <summary>
/// Platform-agnostic JSON dispatcher enforcing NativePrintBridgeGuard and routing
/// authorized thermal print actions to the platform IThermalPrinterTransport via ThermalPrintCoordinator.
/// Used by Cafe.Native (Android Bluetooth Classic SPP / Windows RAW queue) and directly testable
/// with controlled transports.
/// </summary>
public sealed class ThermalPrintBridgeDispatcher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ThermalPrintCoordinator? _coordinator;
    private readonly string _transportKind;
    private ThermalPrinterTarget? _configured;

    public ThermalPrintBridgeDispatcher(IThermalPrinterTransport? transport)
    {
        _coordinator = transport is null ? null : new ThermalPrintCoordinator(transport);
        _transportKind = transport?.TransportKind ?? "None";
    }

    public async Task<string> HandleAsync(
        Uri? approvedOrigin,
        string? callerOriginUrl,
        Guid boundBranchId,
        string boundTerminalId,
        string rawRequestJson,
        CancellationToken ct = default)
    {
        if (!NativePrintBridgeGuard.TryParseJson(rawRequestJson, out var req))
            return JsonSerializer.Serialize(new { ok = false, code = "MALFORMED_JSON", message = "Invalid print bridge request." }, Json);

        var decision = NativePrintBridgeGuard.Validate(
            approvedOrigin, callerOriginUrl, req, boundBranchId, boundTerminalId,
            cashDrawerKickEnabled: _configured?.AllowCashDrawerKick ?? false);

        if (!decision.Allowed)
            return JsonSerializer.Serialize(new { ok = false, code = decision.Code, message = decision.Message }, Json);

        if (_coordinator is null)
            return JsonSerializer.Serialize(new { ok = false, code = "TRANSPORT_UNAVAILABLE", message = "No native thermal transport is active on this platform." }, Json);

        var r = req!;
        switch (r.Action)
        {
            case "status":
                return JsonSerializer.Serialize(new
                {
                    ok = true,
                    transportKind = _transportKind,
                    configured = _configured is not null,
                    printerName = _configured?.Name,
                    printerAddress = _configured?.Address,
                    paperWidthMm = (int)(_configured?.PaperWidth ?? ThermalPaperWidth.Width80mm)
                }, Json);

            case "discover":
            {
                var devices = await _coordinator.DiscoverPairedAsync(ct);
                return JsonSerializer.Serialize(new { ok = true, transportKind = _transportKind, devices }, Json);
            }

            case "configure":
            {
                var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                _configured = new ThermalPrinterTarget(r.PrinterAddress!.Trim(), (r.PrinterName ?? r.PrinterAddress).Trim(), _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                return JsonSerializer.Serialize(new { ok = true, configured = true, printerName = _configured.Name, paperWidthMm = (int)_configured.PaperWidth }, Json);
            }

            case "test-print":
            {
                var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                var target = new ThermalPrinterTarget(r.PrinterAddress!.Trim(), (r.PrinterName ?? r.PrinterAddress).Trim(), _transportKind, width);
                var bytes = ThermalReceiptFormatter.FormatTestPrint(new("Cafe ERP Branch", r.TerminalId, target.Name, width, ThermalCodePage.Cp437, DateTimeOffset.UtcNow));
                var res = await _coordinator.PrintAsync(target, bytes, ct: ct);
                return JsonSerializer.Serialize(new { ok = res.Status == ThermalPrintOutcomeStatus.Delivered, status = res.Status.ToString(), errorCode = res.ErrorCode, message = res.Message, attempts = res.Attempts }, Json);
            }

            case "print-job":
            {
                var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                var target = new ThermalPrinterTarget(r.PrinterAddress!.Trim(), (r.PrinterName ?? r.PrinterAddress).Trim(), _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                var res = await _coordinator.PrintAsync(target, decision.DecodedPayload!, ct: ct);
                return JsonSerializer.Serialize(new { ok = res.Status == ThermalPrintOutcomeStatus.Delivered, jobId = r.JobId, status = res.Status.ToString(), errorCode = res.ErrorCode, message = res.Message, attempts = res.Attempts }, Json);
            }

            default:
                return JsonSerializer.Serialize(new { ok = false, code = "ACTION_DENIED", message = "Unsupported bridge action." }, Json);
        }
    }
}
