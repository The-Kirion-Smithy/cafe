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
    private readonly INativeAuthorityVerifier? _authorityVerifier;
    private readonly ThermalPrintJobLedger _ledger;
    private ThermalPrinterTarget? _configured;

    public ThermalPrintBridgeDispatcher(
        IThermalPrinterTransport? transport,
        INativeAuthorityVerifier? authorityVerifier = null,
        ThermalPrintJobLedger? ledger = null)
    {
        _coordinator = transport is null ? null : new ThermalPrintCoordinator(transport);
        _transportKind = transport?.TransportKind ?? "None";
        _authorityVerifier = authorityVerifier;
        _ledger = ledger ?? new ThermalPrintJobLedger();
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
        {
            return SerializeError(
                requestId: Guid.NewGuid().ToString("D"),
                code: "MALFORMED_JSON",
                message: "Invalid print bridge request.");
        }

        var requestId = !string.IsNullOrWhiteSpace(req!.RequestId)
            ? req.RequestId
            : Guid.NewGuid().ToString("D");

        var decision = NativePrintBridgeGuard.Validate(
            approvedOrigin, callerOriginUrl, req, boundBranchId, boundTerminalId,
            cashDrawerKickEnabled: _configured?.AllowCashDrawerKick ?? false);

        if (!decision.Allowed)
        {
            return SerializeError(requestId, decision.Code, decision.Message);
        }

        if (_coordinator is null)
        {
            return SerializeError(
                requestId,
                "TRANSPORT_UNAVAILABLE",
                "No native thermal transport is active on this platform.");
        }

        var r = req;
        try
        {
            if (_authorityVerifier is not null)
            {
                var auth = await _authorityVerifier.VerifyAsync(approvedOrigin!, r, ct);
                if (!auth.Allowed)
                {
                    var uncertain = string.Equals(auth.Code, "JOB_UNCERTAIN", StringComparison.Ordinal);
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        requestId,
                        code = auth.Code,
                        message = auth.Message,
                        outcome = uncertain ? "Uncertain" : "Failed",
                        status = uncertain ? "Uncertain" : "Failed",
                        safeToRetry = false,
                        requiresPhysicalVerification = uncertain
                    }, Json);
                }
            }

            switch (r.Action)
            {
                case "status":
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        requestId,
                        code = "OK",
                        message = "Bridge status retrieved.",
                        safeToRetry = false,
                        requiresPhysicalVerification = false,
                        transportKind = _transportKind,
                        configured = _configured is not null,
                        printerName = _configured?.Name,
                        printerAddress = _configured?.Address,
                        paperWidthMm = (int)(_configured?.PaperWidth ?? ThermalPaperWidth.Width80mm),
                        authorityVerified = _authorityVerifier is not null,
                        pendingUncertainJobIds = _ledger.GetPendingUncertainJobIds(r.BranchId, r.TerminalId)
                    }, Json);

                case "discover":
                {
                    var devices = await _coordinator.DiscoverPairedAsync(ct);
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        requestId,
                        code = "OK",
                        message = $"Discovered {devices.Count} paired/local printer(s).",
                        safeToRetry = false,
                        requiresPhysicalVerification = false,
                        transportKind = _transportKind,
                        devices
                    }, Json);
                }

                case "configure":
                {
                    var requestedAddress = r.PrinterAddress!.Trim();
                    var devices = await _coordinator.DiscoverPairedAsync(ct);
                    var matched = devices.FirstOrDefault(d => d.Bonded && string.Equals(d.Address.Trim(), requestedAddress, StringComparison.OrdinalIgnoreCase));
                    if (matched is null)
                    {
                        return SerializeError(
                            requestId,
                            "PRINTER_NOT_PAIRED",
                            "Target printer must be a paired/local device returned by discovery before configuration.");
                    }

                    var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                    var displayName = string.IsNullOrWhiteSpace(r.PrinterName) ? matched.Name : r.PrinterName.Trim();
                    _configured = new ThermalPrinterTarget(matched.Address.Trim(), displayName, _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        requestId,
                        code = "OK",
                        message = "Printer configured.",
                        safeToRetry = false,
                        requiresPhysicalVerification = false,
                        configured = true,
                        printerName = _configured.Name,
                        printerAddress = _configured.Address,
                        paperWidthMm = (int)_configured.PaperWidth
                    }, Json);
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
                        {
                            return SerializeError(
                                requestId,
                                "PRINTER_NOT_PAIRED",
                                "Test print requires the configured printer or a paired/local device.");
                        }
                        target = new ThermalPrinterTarget(matched.Address.Trim(), string.IsNullOrWhiteSpace(r.PrinterName) ? matched.Name : r.PrinterName.Trim(), _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                    }
                    var bytes = ThermalReceiptFormatter.FormatTestPrint(new("Cafe ERP Branch", r.TerminalId, target.Name, width, ThermalCodePage.Cp437, DateTimeOffset.UtcNow));
                    var res = await _coordinator.PrintAsync(target, bytes, ct: ct);
                    return SerializePrintOutcome(requestId, jobId: null, res);
                }

                case "print-job":
                {
                    if (_configured is null)
                    {
                        return SerializeError(
                            requestId,
                            "PRINTER_NOT_CONFIGURED",
                            "Configure a paired/local thermal printer before dispatching print jobs.");
                    }
                    if (!string.Equals(r.PrinterAddress!.Trim(), _configured.Address, StringComparison.OrdinalIgnoreCase))
                    {
                        return SerializeError(
                            requestId,
                            "PRINTER_MISMATCH",
                            "Print job target address does not match the configured terminal printer.");
                    }

                    var jobId = r.JobId!.Value;
                    if (!_ledger.TryBeginJob(r.BranchId, r.TerminalId, jobId, out var blockCode, out var blockMessage))
                    {
                        var uncertain = string.Equals(blockCode, "JOB_UNCERTAIN", StringComparison.Ordinal);
                        return JsonSerializer.Serialize(new
                        {
                            ok = false,
                            requestId,
                            code = blockCode,
                            message = blockMessage,
                            jobId,
                            outcome = uncertain ? "Uncertain" : "Failed",
                            status = uncertain ? "Uncertain" : "Failed",
                            safeToRetry = false,
                            requiresPhysicalVerification = uncertain
                        }, Json);
                    }

                    var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                    var target = _configured with { PaperWidth = width };

                    ThermalPrintResult res;
                    try
                    {
                        res = await _coordinator.PrintAsync(target, decision.DecodedPayload!, ct: ct);
                    }
                    catch (ThermalPermissionDeniedException ex)
                    {
                        _ledger.CompleteJob(r.BranchId, r.TerminalId, jobId, ThermalPrintOutcomeStatus.Failed, ex.Message);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _ledger.CompleteJob(r.BranchId, r.TerminalId, jobId, ThermalPrintOutcomeStatus.Uncertain, ex.Message);
                        throw;
                    }

                    _ledger.CompleteJob(r.BranchId, r.TerminalId, jobId, res.Status, res.Message ?? res.ErrorCode);
                    return SerializePrintOutcome(requestId, jobId, res);
                }

                default:
                    return SerializeError(requestId, "ACTION_DENIED", "Unsupported bridge action.");
            }
        }
        catch (OperationCanceledException)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                requestId,
                code = "CANCELLED",
                outcome = "Failed",
                status = "Failed",
                message = "Thermal print bridge request was cancelled.",
                safeToRetry = false,
                requiresPhysicalVerification = false
            }, Json);
        }
        catch (ThermalPermissionDeniedException ex)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                requestId,
                code = "PERMISSION_DENIED",
                outcome = "Failed",
                status = "Failed",
                message = ex.Message,
                safeToRetry = true,
                requiresPhysicalVerification = false
            }, Json);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                requestId,
                code = "BRIDGE_TRANSPORT_ERROR",
                outcome = "Failed",
                status = "Failed",
                message = ex.Message,
                safeToRetry = false,
                requiresPhysicalVerification = false
            }, Json);
        }
    }

    private static string SerializeError(string requestId, string code, string message) =>
        JsonSerializer.Serialize(new
        {
            ok = false,
            requestId,
            code,
            outcome = "Failed",
            status = "Failed",
            message,
            safeToRetry = false,
            requiresPhysicalVerification = false
        }, Json);

    private static string SerializePrintOutcome(string requestId, Guid? jobId, ThermalPrintResult res)
    {
        var outcome = res.Status.ToString();
        var safeToRetry = res.Status == ThermalPrintOutcomeStatus.Failed &&
                          res.ErrorCode is "CONNECT_FAILED" or "DISCONNECTED" or "PERMISSION_DENIED" or "WRITE_FAILED";
        var requiresPhysicalVerification = res.Status == ThermalPrintOutcomeStatus.Uncertain;
        var code = res.Status == ThermalPrintOutcomeStatus.Delivered
            ? "OK"
            : (res.ErrorCode ?? (requiresPhysicalVerification ? "JOB_UNCERTAIN" : "PRINT_FAILED"));

        return JsonSerializer.Serialize(new
        {
            ok = res.Status == ThermalPrintOutcomeStatus.Delivered,
            requestId,
            code,
            jobId,
            outcome,
            status = outcome,
            errorCode = res.ErrorCode,
            message = res.Message ?? code,
            attempts = res.Attempts,
            safeToRetry,
            requiresPhysicalVerification
        }, Json);
    }
}
