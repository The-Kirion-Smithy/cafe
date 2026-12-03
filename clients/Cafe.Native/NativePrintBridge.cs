using Cafe.Printing;

namespace Cafe.Native;

public sealed class NativePrintBridge
{
    private readonly ThermalPrintBridgeDispatcher _dispatcher;
    public NativePrintBridge(IThermalPrinterTransport? transport) => _dispatcher = new(transport);
    public Task<string> HandleAsync(Uri? approvedOrigin, string? callerOriginUrl, Guid boundBranchId, string boundTerminalId, string rawRequestJson, CancellationToken ct = default) =>
        _dispatcher.HandleAsync(approvedOrigin, callerOriginUrl, boundBranchId, boundTerminalId, rawRequestJson, ct);
}
