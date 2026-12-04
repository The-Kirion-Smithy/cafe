namespace Cafe.Printing;

public enum ThermalPrintOutcomeStatus
{
    Delivered = 1,
    Failed = 2,
    Uncertain = 3
}

public sealed record ThermalPrinterDevice(string Address, string Name, string TransportKind, bool Bonded);

public sealed record ThermalPrinterTarget(
    string Address,
    string Name,
    string TransportKind,
    ThermalPaperWidth PaperWidth = ThermalPaperWidth.Width80mm,
    ThermalCodePage CodePage = ThermalCodePage.Cp437,
    bool AllowCashDrawerKick = false);

public sealed record ThermalPrintResult(
    ThermalPrintOutcomeStatus Status,
    string? ErrorCode,
    string? Message,
    int Attempts,
    DateTimeOffset CompletedAtUtc);

/// <summary>
/// Platform transport abstraction (Android Bluetooth Classic SPP/RFCOMM, Windows RAW print queue,
/// or controlled test doubles). Implementations MUST distinguish pre-write connection failures
/// (safe to retry) from mid-write/post-write uncertainty (MUST return Uncertain, never silently retry).
/// </summary>
public interface IThermalPrinterTransport
{
    string TransportKind { get; }
    Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default);
    Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default);
}

public sealed class ThermalPrintCoordinator
{
    public const int MaxPayloadBytes = 64 * 1024;
    private readonly IThermalPrinterTransport _transport;
    private readonly int _maxConnectAttempts;
    private readonly TimeSpan _defaultTimeout;

    public ThermalPrintCoordinator(IThermalPrinterTransport transport, int maxConnectAttempts = 2, TimeSpan? defaultTimeout = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _maxConnectAttempts = Math.Clamp(maxConnectAttempts, 1, 3);
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(10);
    }

    public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default) =>
        _transport.DiscoverPairedAsync(ct);

    /// <summary>
    /// Dispatches ESC/POS bytes to the configured printer.
    /// Retries ONLY on pre-transmission connection errors ("CONNECT_FAILED" / "DISCONNECTED").
    /// Mid-write errors or timeouts return Uncertain immediately so callers NEVER double-print blindly.
    /// </summary>
    public async Task<ThermalPrintResult> PrintAsync(ThermalPrinterTarget target, byte[] escPosBytes, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (target is null || !NativePrintBridgeGuard.IsSafePrinterAddress(target.Address))
            return new(ThermalPrintOutcomeStatus.Failed, "INVALID_TARGET", "Valid local or paired printer target address is required.", 0, DateTimeOffset.UtcNow);
        if (escPosBytes is null || escPosBytes.Length == 0)
            return new(ThermalPrintOutcomeStatus.Failed, "EMPTY_PAYLOAD", "ESC/POS payload cannot be empty.", 0, DateTimeOffset.UtcNow);
        if (escPosBytes.Length > MaxPayloadBytes)
            return new(ThermalPrintOutcomeStatus.Failed, "PAYLOAD_TOO_LARGE", $"ESC/POS payload exceeds {MaxPayloadBytes} bytes.", 0, DateTimeOffset.UtcNow);
        if (!target.AllowCashDrawerKick && NativePrintBridgeGuard.ContainsCashDrawerKick(escPosBytes))
            return new(ThermalPrintOutcomeStatus.Failed, "UNAUTHORIZED_DRAWER_KICK", "ESC/POS payload contains a cash-drawer pulse while drawer kick is disabled.", 0, DateTimeOffset.UtcNow);

        var effectiveTimeout = timeout ?? _defaultTimeout;
        ThermalPrintResult? last = null;
        for (var attempt = 1; attempt <= _maxConnectAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            last = await _transport.SendEscPosAsync(target, escPosBytes, effectiveTimeout, ct);
            if (last.Status == ThermalPrintOutcomeStatus.Delivered)
                return last with { Attempts = attempt };
            if (last.Status == ThermalPrintOutcomeStatus.Uncertain)
                return last with { Attempts = attempt }; // NEVER auto-retry uncertain delivery!
            if (last.ErrorCode is not ("CONNECT_FAILED" or "DISCONNECTED"))
                return last with { Attempts = attempt }; // e.g., OUT_OF_PAPER or COVER_OPEN: surface immediately.
        }
        return (last ?? new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "UNKNOWN", "Print failed.", _maxConnectAttempts, DateTimeOffset.UtcNow))
            with { Attempts = _maxConnectAttempts };
    }
}
