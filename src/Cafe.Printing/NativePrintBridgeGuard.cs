using System.Text.Json;

namespace Cafe.Printing;

public sealed record NativePrintBridgeRequest(
    string Action,
    Guid BranchId,
    string TerminalId,
    Guid? JobId = null,
    string? PrinterAddress = null,
    string? PrinterName = null,
    int PaperWidthMm = 80,
    string? EscPosBase64 = null,
    bool RequestCashDrawerKick = false,
    string? RequestId = null,
    string? ApiProfile = null,
    bool IsReprint = false,
    int CopyNumber = 0);

public sealed record NativePrintBridgeDecision(bool Allowed, string Code, string Message, byte[]? DecodedPayload = null);

/// <summary>
/// Origin-, scope-, and action-restricted bridge guard between the authenticated Cafe web shell
/// and native printer transport. Rejects non-HTTPS origins, cross-origin callers, unknown actions,
/// oversized payloads, raw cash-drawer kicks when disabled, and malformed device bindings.
/// </summary>
public static class NativePrintBridgeGuard
{
    public static readonly IReadOnlySet<string> AllowedActions = new HashSet<string>(StringComparer.Ordinal)
    {
        "discover",
        "configure",
        "test-print",
        "print-job",
        "status"
    };

    public static bool IsApprovedOrigin(Uri? approvedOrigin, string? callerOriginUrl)
    {
        if (approvedOrigin is null || !approvedOrigin.IsAbsoluteUri || approvedOrigin.Scheme != Uri.UriSchemeHttps)
            return false;
        if (!Uri.TryCreate(callerOriginUrl?.Trim(), UriKind.Absolute, out var caller))
            return false;
        if (caller.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(caller.UserInfo))
            return false;
        return string.Equals(approvedOrigin.IdnHost, caller.IdnHost, StringComparison.OrdinalIgnoreCase)
               && approvedOrigin.Port == caller.Port;
    }

    public static NativePrintBridgeDecision Validate(
        Uri? approvedOrigin,
        string? callerOriginUrl,
        NativePrintBridgeRequest? request,
        Guid boundBranchId,
        string boundTerminalId,
        bool cashDrawerKickEnabled = false,
        bool authoritativePayloadRequired = false)
    {
        if (!IsApprovedOrigin(approvedOrigin, callerOriginUrl))
            return new(false, "ORIGIN_DENIED", "Native print bridge only accepts calls from the approved HTTPS origin.");
        if (request is null)
            return new(false, "INVALID_REQUEST", "Bridge request payload is required.");
        if (!AllowedActions.Contains(request.Action))
            return new(false, "ACTION_DENIED", $"Bridge action '{request.Action}' is not permitted.");
        if (boundBranchId == Guid.Empty || request.BranchId != boundBranchId)
            return new(false, "BRANCH_MISMATCH", "Bridge request branch does not match active terminal branch.");
        if (string.IsNullOrWhiteSpace(boundTerminalId) || !string.Equals(request.TerminalId?.Trim(), boundTerminalId.Trim(), StringComparison.Ordinal))
            return new(false, "TERMINAL_MISMATCH", "Bridge request terminal does not match active terminal.");
        if (request.RequestCashDrawerKick && !cashDrawerKickEnabled)
            return new(false, "DRAWER_KICK_DISABLED", "Cash drawer kick is disabled by terminal configuration.");
        if (request.PaperWidthMm is not (80 or 58))
            return new(false, "INVALID_WIDTH", "Only 80mm and 58mm thermal paper widths are supported.");

        if (request.Action is "configure" or "test-print" or "print-job")
        {
            if (!IsSafePrinterAddress(request.PrinterAddress))
                return new(false, "INVALID_PRINTER", "Valid local or paired printer address/queue name is required; remote UNC paths and control characters are rejected.");
            if (request.PrinterName is not null && !IsSafePrinterLabel(request.PrinterName))
                return new(false, "INVALID_PRINTER", "Printer display name exceeds bounds or contains control characters.");
        }

        if (request.Action == "print-job")
        {
            if (request.JobId is null || request.JobId == Guid.Empty)
                return new(false, "JOB_ID_REQUIRED", "Durable print job ID is required for print-job action.");
            // Native hosts fetch and render the authenticated server job; never accept UI bytes there.
            if (authoritativePayloadRequired && string.IsNullOrWhiteSpace(request.EscPosBase64))
                return new(true, "OK", "Server payload verification required before dispatch.");
            if (string.IsNullOrWhiteSpace(request.EscPosBase64))
                return new(false, "PAYLOAD_REQUIRED", "ESC/POS payload is required for print-job action.");
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(request.EscPosBase64);
            }
            catch (FormatException)
            {
                return new(false, "INVALID_BASE64", "ESC/POS payload is not valid base64.");
            }
            if (decoded.Length == 0 || decoded.Length > ThermalPrintCoordinator.MaxPayloadBytes)
                return new(false, "PAYLOAD_BOUNDS", $"ESC/POS payload must be between 1 and {ThermalPrintCoordinator.MaxPayloadBytes} bytes.");
            // Inspect for unauthorized cash drawer kick (ESC p or DLE DC4 0x01) if disabled.
            if (!cashDrawerKickEnabled && ContainsCashDrawerKick(decoded))
                return new(false, "UNAUTHORIZED_DRAWER_KICK", "Payload contains ESC/POS cash-drawer pulse while drawer kick is disabled.");
            return new(true, "OK", "Authorized print-job request.", decoded);
        }

        return new(true, "OK", "Authorized bridge request.");
    }

    public static bool IsSafePrinterAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        var trimmed = address.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 128) return false;
        // Block UNC / remote SMB printer paths (\\host\queue or //host/queue).
        if (trimmed.StartsWith("\\\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return false;
        foreach (var ch in trimmed)
            if (ch < 0x20 || ch == 0x7F) return false;
        return true;
    }

    public static bool IsSafePrinterLabel(string label)
    {
        var trimmed = label.Trim();
        if (trimmed.Length > 128) return false;
        foreach (var ch in trimmed)
            if (ch < 0x20 || ch == 0x7F) return false;
        return true;
    }

    public static bool ContainsCashDrawerKick(ReadOnlySpan<byte> payload)
    {
        for (var i = 0; i < payload.Length; i++)
        {
            // Standard ESC p (0x1B 0x70)
            if (i < payload.Length - 1 && payload[i] == 0x1B && payload[i + 1] == 0x70)
                return true;
            // Real-time pulse DLE DC4 fn=1 (0x10 0x14 0x01)
            if (i < payload.Length - 2 && payload[i] == 0x10 && payload[i + 1] == 0x14 && payload[i + 2] == 0x01)
                return true;
        }
        return false;
    }

    public static bool TryParseJson(string rawJson, out NativePrintBridgeRequest? request)
    {
        request = null;
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length > 128 * 1024) return false;
        try
        {
            request = JsonSerializer.Deserialize<NativePrintBridgeRequest>(rawJson, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return request is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
