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
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly object _configGate = new();
    private ThermalPrinterTarget? _configured;
    private Guid _configuredBranchId;
    private string _configuredTerminalId = string.Empty;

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

    public void ClearConfiguration()
    {
        lock (_configGate)
        {
            _configured = null;
            _configuredBranchId = Guid.Empty;
            _configuredTerminalId = string.Empty;
        }
    }

    private ThermalPrinterTarget? GetConfiguredFor(Guid branchId, string? terminalId)
    {
        var normalizedTerminal = (terminalId ?? string.Empty).Trim();
        lock (_configGate)
        {
            if (_configured is null ||
                _configuredBranchId != branchId ||
                !string.Equals(_configuredTerminalId, normalizedTerminal, StringComparison.Ordinal))
            {
                return null;
            }
            return _configured;
        }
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

        var scopedConfigured = GetConfiguredFor(req.BranchId, req.TerminalId);
        var decision = NativePrintBridgeGuard.Validate(
            approvedOrigin, callerOriginUrl, req, boundBranchId, boundTerminalId,
            cashDrawerKickEnabled: scopedConfigured?.AllowCashDrawerKick ?? false,
            authoritativePayloadRequired: _authorityVerifier is not null);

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
        var dispatchedToTransport = false;
        try
        {
            NativeAuthorityResult? auth = null;
            if (_authorityVerifier is not null)
            {
                auth = await _authorityVerifier.VerifyAsync(approvedOrigin!, r, ct);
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
                {
                    var activeConfig = GetConfiguredFor(r.BranchId, r.TerminalId);
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        requestId,
                        code = "OK",
                        message = "Bridge status retrieved.",
                        safeToRetry = false,
                        requiresPhysicalVerification = false,
                        transportKind = _transportKind,
                        configured = activeConfig is not null,
                        printerName = activeConfig?.Name,
                        printerAddress = activeConfig?.Address,
                        paperWidthMm = (int)(activeConfig?.PaperWidth ?? ThermalPaperWidth.Width80mm),
                        authorityVerified = _authorityVerifier is not null,
                        pendingUncertainJobIds = _ledger.GetPendingUncertainJobIds(r.BranchId, r.TerminalId)
                    }, Json);
                }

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
                    await _ioGate.WaitAsync(ct);
                    try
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
                        var nextTarget = new ThermalPrinterTarget(matched.Address.Trim(), displayName, _transportKind, width, ThermalCodePage.Cp437, AllowCashDrawerKick: false);
                        lock (_configGate)
                        {
                            _configured = nextTarget;
                            _configuredBranchId = r.BranchId;
                            _configuredTerminalId = r.TerminalId.Trim();
                        }
                        return JsonSerializer.Serialize(new
                        {
                            ok = true,
                            requestId,
                            code = "OK",
                            message = "Printer configured.",
                            safeToRetry = false,
                            requiresPhysicalVerification = false,
                            configured = true,
                            printerName = nextTarget.Name,
                            printerAddress = nextTarget.Address,
                            paperWidthMm = (int)nextTarget.PaperWidth
                        }, Json);
                    }
                    finally
                    {
                        _ioGate.Release();
                    }
                }

                case "test-print":
                {
                    await _ioGate.WaitAsync(ct);
                    try
                    {
                        var requestedAddress = r.PrinterAddress!.Trim();
                        ThermalPrinterTarget target;
                        var width = r.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                        var activeConfig = GetConfiguredFor(r.BranchId, r.TerminalId);
                        if (activeConfig is not null && string.Equals(activeConfig.Address, requestedAddress, StringComparison.OrdinalIgnoreCase))
                        {
                            target = activeConfig with { PaperWidth = width };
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
                        var branchName = string.IsNullOrWhiteSpace(auth?.VerifiedBranchName) ? "Cafe ERP Branch" : auth.VerifiedBranchName!;
                        var bytes = ThermalReceiptFormatter.FormatTestPrint(new(branchName, r.TerminalId, target.Name, width, target.CodePage, DateTimeOffset.UtcNow));
                        ct.ThrowIfCancellationRequested();
                        dispatchedToTransport = true;
                        var res = await _coordinator.PrintAsync(target, bytes, ct: ct);
                        return SerializePrintOutcome(requestId, jobId: null, res);
                    }
                    finally
                    {
                        _ioGate.Release();
                    }
                }

                case "print-job":
                {
                    await _ioGate.WaitAsync(ct);
                    try
                    {
                        var activeConfig = GetConfiguredFor(r.BranchId, r.TerminalId);
                        if (activeConfig is null)
                        {
                            return SerializeError(
                                requestId,
                                "PRINTER_NOT_CONFIGURED",
                                "Configure a paired/local thermal printer before dispatching print jobs.");
                        }
                        if (!string.Equals(r.PrinterAddress!.Trim(), activeConfig.Address, StringComparison.OrdinalIgnoreCase))
                        {
                            return SerializeError(
                                requestId,
                                "PRINTER_MISMATCH",
                                "Print job target address does not match the configured terminal printer.");
                        }

                        byte[] payloadToPrint;
                        if (_authorityVerifier is not null)
                        {
                            if (auth?.AuthoritativeEscPosBytes is null || auth.AuthoritativeEscPosBytes.Length == 0)
                            {
                                return SerializeError(
                                    requestId,
                                    "JOB_UNVERIFIED",
                                    "Authoritative server print payload was not provided.");
                            }
                            if (!activeConfig.AllowCashDrawerKick && NativePrintBridgeGuard.ContainsCashDrawerKick(auth.AuthoritativeEscPosBytes))
                            {
                                return SerializeError(
                                    requestId,
                                    "UNAUTHORIZED_DRAWER_KICK",
                                    "Payload contains ESC/POS cash-drawer pulse while drawer kick is disabled.");
                            }
                            payloadToPrint = auth.AuthoritativeEscPosBytes;
                        }
                        else
                        {
                            payloadToPrint = decision.DecodedPayload!;
                        }

                        var jobId = r.JobId!.Value;
                        ct.ThrowIfCancellationRequested();
                        if (!_ledger.TryBeginJob(
                                r.BranchId,
                                r.TerminalId,
                                jobId,
                                out var blockCode,
                                out var blockMessage,
                                serverResolvedRetry: auth?.ServerResolvedRetry ?? false,
                                serverUpdatedAtUtc: auth?.ServerUpdatedAtUtc))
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
                        var target = activeConfig with { PaperWidth = width };

                        ThermalPrintResult res;
                        try
                        {
                            dispatchedToTransport = true;
                            res = await _coordinator.PrintAsync(target, payloadToPrint, ct: ct);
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
                    finally
                    {
                        _ioGate.Release();
                    }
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
                outcome = dispatchedToTransport ? "Uncertain" : "Failed",
                status = dispatchedToTransport ? "Uncertain" : "Failed",
                message = dispatchedToTransport
                    ? "Thermal print bridge request was cancelled during transmission; verify physical paper before retrying."
                    : "Thermal print bridge request was cancelled.",
                safeToRetry = false,
                requiresPhysicalVerification = dispatchedToTransport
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
                code = dispatchedToTransport ? "WRITE_INTERRUPTED" : "BRIDGE_TRANSPORT_ERROR",
                outcome = dispatchedToTransport ? "Uncertain" : "Failed",
                status = dispatchedToTransport ? "Uncertain" : "Failed",
                message = ex.Message,
                safeToRetry = false,
                requiresPhysicalVerification = dispatchedToTransport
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
