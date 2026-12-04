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
        try
        {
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
                    var requestedAddress = r.PrinterAddress!.Trim();
                    var devices = await _coordinator.DiscoverPairedAsync(ct);
                    var matched = devices.FirstOrDefault(d => d.Bonded && string.Equals(d.Address.Trim(), requestedAddress, StringComparison.OrdinalIgnoreCase));
                    if (matched is null)
                        return JsonSerializer.Serialize(new { ok = false, code = "PRINTER_NOT_PAIRED", message = "Target printer must be a paired/local device returned by discovery before configuration." }, Json);

                    var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                    var displayName = string.IsNullOrWhiteSpace(r.PrinterName) ? matched.Name : r.PrinterName.Trim();
                    _configured = new ThermalPrinterTarget(matched.Address.Trim(), displayName, _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                    return JsonSerializer.Serialize(new { ok = true, configured = true, printerName = _configured.Name, printerAddress = _configured.Address, paperWidthMm = (int)_configured.PaperWidth }, Json);
                }

                case "test-print":
                {
                    var requestedAddress = r.PrinterAddress!.Trim();
                    ThermalPrinterTarget target;
                    var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                    if (_configured is not null && string.Equals(_configured.Address, requestedAddress, StringComparison.OrdinalIgnoreCase))
                    {
                        target = _configured with { PaperWidth = width };
                    }
                    else
                    {
                        var devices = await _coordinator.DiscoverPairedAsync(ct);
                        var matched = devices.FirstOrDefault(d => d.Bonded && string.Equals(d.Address.Trim(), requestedAddress, StringComparison.OrdinalIgnoreCase));
                        if (matched is null)
                            return JsonSerializer.Serialize(new { ok = false, code = "PRINTER_NOT_PAIRED", message = "Test print requires the configured printer or a paired/local device." }, Json);
                        target = new ThermalPrinterTarget(matched.Address.Trim(), string.IsNullOrWhiteSpace(r.PrinterName) ? matched.Name : r.PrinterName.Trim(), _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                    }
                    var bytes = ThermalReceiptFormatter.FormatTestPrint(new("Cafe ERP Branch", r.TerminalId, target.Name, width, ThermalCodePage.Cp437, DateTimeOffset.UtcNow));
                    var res = await _coordinator.PrintAsync(target, bytes, ct: ct);
                    return JsonSerializer.Serialize(new { ok = res.Status == ThermalPrintOutcomeStatus.Delivered, status = res.Status.ToString(), errorCode = res.ErrorCode, message = res.Message, attempts = res.Attempts }, Json);
                }

                case "print-job":
                {
                    if (_configured is null)
                        return JsonSerializer.Serialize(new { ok = false, code = "PRINTER_NOT_CONFIGURED", message = "Configure a paired/local thermal printer before dispatching print jobs." }, Json);
                    if (!string.Equals(r.PrinterAddress!.Trim(), _configured.Address, StringComparison.OrdinalIgnoreCase))
                        return JsonSerializer.Serialize(new { ok = false, code = "PRINTER_MISMATCH", message = "Print job target address does not match the configured terminal printer." }, Json);

                    var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                    var target = _configured with { PaperWidth = width };
                    var res = await _coordinator.PrintAsync(target, decision.DecodedPayload!, ct: ct);
                    return JsonSerializer.Serialize(new { ok = res.Status == ThermalPrintOutcomeStatus.Delivered, jobId = r.JobId, status = res.Status.ToString(), errorCode = res.ErrorCode, message = res.Message, attempts = res.Attempts }, Json);
                }

                default:
                    return JsonSerializer.Serialize(new { ok = false, code = "ACTION_DENIED", message = "Unsupported bridge action." }, Json);
            }
        }
        catch (OperationCanceledException)
        {
            return JsonSerializer.Serialize(new { ok = false, code = "CANCELLED", message = "Thermal print bridge request was cancelled." }, Json);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, code = "BRIDGE_TRANSPORT_ERROR", message = ex.Message }, Json);
        }
    }
}
