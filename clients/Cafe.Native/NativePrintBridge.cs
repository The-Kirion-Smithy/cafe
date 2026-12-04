using System.Text.Json;
using Cafe.Printing;

namespace Cafe.Native;

public sealed class NativePrintBridge
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly ThermalPrintBridgeDispatcher _dispatcher;
    private readonly bool _hasAuthorityVerifier;
    private bool _isAttached;
    private Uri? _approvedOrigin;
    private bool _isNavigating;

    public event Action? Detached;

    public NativePrintBridge(
        IThermalPrinterTransport? transport,
        INativeAuthorityVerifier? authorityVerifier = null,
        ThermalPrintJobLedger? ledger = null)
    {
        _hasAuthorityVerifier = authorityVerifier is not null;
        _dispatcher = new ThermalPrintBridgeDispatcher(transport, authorityVerifier, ledger);
    }

    public bool IsAttached
    {
        get { lock (_gate) return _isAttached; }
    }

    public Uri? ApprovedOrigin
    {
        get { lock (_gate) return _approvedOrigin; }
    }

    public bool IsNavigating
    {
        get { lock (_gate) return _isNavigating; }
    }

    public void Attach(Uri approvedOrigin)
    {
        if (!NativePrintBridgeGuard.IsApprovedOrigin(approvedOrigin, approvedOrigin?.AbsoluteUri))
        {
            Detach();
            throw new ArgumentException("Approved origin must be an absolute HTTPS URI without credentials.", nameof(approvedOrigin));
        }

        var normalized = new Uri(approvedOrigin!.GetLeftPart(UriPartial.Authority) + "/");
        lock (_gate)
        {
            _approvedOrigin = normalized;
            _isAttached = true;
        }
    }

    public void Detach()
    {
        bool wasAttached;
        lock (_gate)
        {
            wasAttached = _isAttached || _approvedOrigin is not null;
            _isAttached = false;
            _approvedOrigin = null;
        }
        if (wasAttached)
            Detached?.Invoke();
    }

    public void SetNavigating(bool navigating)
    {
        lock (_gate)
        {
            _isNavigating = navigating;
        }
    }

    public Task<string> HandleAsync(
        Uri? approvedOrigin,
        string? callerOriginUrl,
        Guid boundBranchId,
        string boundTerminalId,
        string rawRequestJson,
        CancellationToken ct = default) =>
        _dispatcher.HandleAsync(approvedOrigin, callerOriginUrl, boundBranchId, boundTerminalId, rawRequestJson, ct);

    public async Task<string> HandleWebMessageAsync(
        string? callerUrl,
        bool isMainFrame,
        string rawRequestJson,
        CancellationToken ct = default)
    {
        var hasParsed = NativePrintBridgeGuard.TryParseJson(rawRequestJson, out var parsed);
        var requestId = !string.IsNullOrWhiteSpace(parsed?.RequestId)
            ? parsed.RequestId
            : Guid.NewGuid().ToString("D");

        bool isAttached;
        Uri? approvedOrigin;
        bool isNavigating;
        lock (_gate)
        {
            isAttached = _isAttached;
            approvedOrigin = _approvedOrigin;
            isNavigating = _isNavigating;
        }

        if (!isAttached || approvedOrigin is null)
            return ErrorJson(requestId, "DETACHED", "Native print bridge is detached.");

        if (isNavigating)
            return ErrorJson(requestId, "DETACHED", "Native print bridge is suspended during navigation.");

        if (!isMainFrame)
            return ErrorJson(requestId, "FRAME_DENIED", "Native print bridge only accepts messages from the main frame.");

        if (!NativePrintBridgeGuard.IsApprovedOrigin(approvedOrigin, callerUrl))
            return ErrorJson(requestId, "ORIGIN_DENIED", "Native print bridge only accepts calls from the approved HTTPS origin.");

        if (!hasParsed || parsed is null)
            return ErrorJson(requestId, "MALFORMED_JSON", "Invalid print bridge request.");

        if (!_hasAuthorityVerifier)
            return ErrorJson(requestId, "SESSION_UNVERIFIED", "Server authority verifier is required for WebView bridge messages.");

        var responseJson = await _dispatcher.HandleAsync(
            approvedOrigin,
            callerUrl,
            parsed.BranchId,
            parsed.TerminalId ?? string.Empty,
            rawRequestJson,
            ct);

        if (HasCode(responseJson, "SESSION_UNVERIFIED"))
            Detach();

        return responseJson;
    }

    private static bool HasCode(string responseJson, string expectedCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("code", out var codeEl) &&
                codeEl.ValueKind == JsonValueKind.String)
            {
                return string.Equals(codeEl.GetString(), expectedCode, StringComparison.Ordinal);
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    private static string ErrorJson(string requestId, string code, string message) =>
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
}
