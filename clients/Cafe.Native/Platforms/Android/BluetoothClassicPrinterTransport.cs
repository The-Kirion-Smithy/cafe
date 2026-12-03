#if ANDROID
using Android.Bluetooth;
using Android.Content;
using Cafe.Printing;
using Java.Util;

namespace Cafe.Native;

/// <summary>
/// Brand-independent Android Bluetooth Classic (SPP / RFCOMM UUID 00001101-0000-1000-8000-00805F9B34FB)
/// transport for 80mm / 58mm ESC/POS thermal receipt printers.
/// Explicitly distinguishes pre-write connection failure (Failed) from post-write-start errors (Uncertain)
/// so callers never blindly double-print after an interrupted Bluetooth stream.
/// </summary>
public sealed class BluetoothClassicPrinterTransport : IThermalPrinterTransport
{
    private static readonly UUID SppUuid = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;
    private readonly Context _context;

    public string TransportKind => "BluetoothClassic";

    public BluetoothClassicPrinterTransport(Context context) =>
        _context = context ?? throw new ArgumentNullException(nameof(context));

    private BluetoothAdapter? ResolveAdapter()
    {
        var mgr = _context.GetSystemService(Context.BluetoothService) as BluetoothManager;
        return mgr?.Adapter;
    }

    public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default)
    {
        var adapter = ResolveAdapter();
        if (adapter is null || !adapter.IsEnabled)
            return Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>(Array.Empty<ThermalPrinterDevice>());

        var bonded = adapter.BondedDevices;
        if (bonded is null || bonded.Count == 0)
            return Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>(Array.Empty<ThermalPrinterDevice>());

        var list = bonded
            .Where(d => !string.IsNullOrWhiteSpace(d.Address))
            .Select(d => new ThermalPrinterDevice(d.Address!, d.Name ?? "Paired Bluetooth Printer", TransportKind, true))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>(list);
    }

    public async Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default)
    {
        var adapter = ResolveAdapter();
        if (adapter is null || !adapter.IsEnabled)
            return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Bluetooth adapter is disabled or unavailable.", 1, DateTimeOffset.UtcNow);

        BluetoothDevice? device;
        try
        {
            device = adapter.GetRemoteDevice(target.Address.Trim());
        }
        catch (Exception ex)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "INVALID_ADDRESS", $"Invalid Bluetooth address: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }

        if (device is null)
            return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Paired Bluetooth printer not found.", 1, DateTimeOffset.UtcNow);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        BluetoothSocket? socket = null;
        var writeStarted = false;
        try
        {
            socket = device.CreateRfcommSocketToServiceRecord(SppUuid);
            if (socket is null)
                return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Could not allocate RFCOMM SPP socket.", 1, DateTimeOffset.UtcNow);

            await Task.Run(() => socket.Connect(), cts.Token);
            var stream = socket.OutputStream;
            if (stream is null)
                return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Bluetooth socket output stream unavailable.", 1, DateTimeOffset.UtcNow);

            writeStarted = true;
            // Write in small chunks so generic 80mm thermal printer buffers do not overflow.
            const int chunkSize = 512;
            for (var offset = 0; offset < payload.Length; offset += chunkSize)
            {
                cts.Token.ThrowIfCancellationRequested();
                var count = Math.Min(chunkSize, payload.Length - offset);
                await stream.WriteAsync(payload, offset, count, cts.Token);
            }
            await stream.FlushAsync(cts.Token);
            return new(ThermalPrintOutcomeStatus.Delivered, null, $"Delivered {payload.Length} ESC/POS bytes via Bluetooth SPP.", 1, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (!writeStarted)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", $"Bluetooth SPP connect failed: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            return new(ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED", $"Bluetooth stream interrupted after write began; inspect physical receipt before retrying: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }
        finally
        {
            try { socket?.Close(); } catch { /* ignore cleanup error */ }
            socket?.Dispose();
        }
    }
}
#endif
