#if ANDROID
using Android.Bluetooth;
using Android.Content;
using Cafe.Printing;
using Java.Util;
using Microsoft.Maui.ApplicationModel;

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

    private sealed class BluetoothConnectRuntimePermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? [(Android.Manifest.Permission.BluetoothConnect, true)]
                : Array.Empty<(string, bool)>();
    }

    private async Task<bool> EnsureBluetoothConnectPermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) ||
            Android.OS.Build.VERSION.SdkInt < Android.OS.BuildVersionCodes.S)
            return true;

        if (AndroidX.Core.Content.ContextCompat.CheckSelfPermission(
                _context, Android.Manifest.Permission.BluetoothConnect) == Android.Content.PM.Permission.Granted)
            return true;

        try
        {
            var status = await MainThread.InvokeOnMainThreadAsync(
                () => Permissions.RequestAsync<BluetoothConnectRuntimePermission>());
            return status == PermissionStatus.Granted;
        }
        catch
        {
            return false;
        }
    }

    private BluetoothAdapter? ResolveAdapter()
    {
        var mgr = _context.GetSystemService(Context.BluetoothService) as BluetoothManager;
        return mgr?.Adapter;
    }

    public async Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default)
    {
        if (!await EnsureBluetoothConnectPermissionAsync())
            throw new ThermalPermissionDeniedException("Bluetooth connect permission is required to discover paired printers.");

        var adapter = ResolveAdapter();
        if (adapter is null || !adapter.IsEnabled)
            return Array.Empty<ThermalPrinterDevice>();

        try
        {
            var bonded = adapter.BondedDevices;
            if (bonded is null || bonded.Count == 0)
                return Array.Empty<ThermalPrinterDevice>();

            return bonded
                .Where(d => !string.IsNullOrWhiteSpace(d.Address))
                .Select(d => new ThermalPrinterDevice(d.Address!.Trim().ToUpperInvariant(), d.Name ?? "Paired Bluetooth Printer", TransportKind, true))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Java.Lang.SecurityException)
        {
            throw new ThermalPermissionDeniedException("Bluetooth connect permission is required to discover paired printers.");
        }
    }

    public async Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!await EnsureBluetoothConnectPermissionAsync())
            return new(ThermalPrintOutcomeStatus.Failed, "PERMISSION_DENIED", "Bluetooth connect permission is required to print.", 1, DateTimeOffset.UtcNow);

        var adapter = ResolveAdapter();
        if (adapter is null || !adapter.IsEnabled)
            return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Bluetooth adapter is disabled or unavailable.", 1, DateTimeOffset.UtcNow);

        BluetoothDevice? device;
        try
        {
            var normalizedMac = target.Address.Trim().ToUpperInvariant();
            device = adapter.GetRemoteDevice(normalizedMac);
        }
        catch (Java.Lang.SecurityException ex)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "PERMISSION_DENIED", $"Bluetooth permission required: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "INVALID_ADDRESS", $"Invalid Bluetooth address: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }

        if (device is null)
            return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Paired Bluetooth printer not found.", 1, DateTimeOffset.UtcNow);

        try
        {
            if (device.BondState != Bond.Bonded)
                return new(ThermalPrintOutcomeStatus.Failed, "PRINTER_NOT_PAIRED", "Target Bluetooth printer must be paired/bonded before printing.", 1, DateTimeOffset.UtcNow);
        }
        catch (Java.Lang.SecurityException ex)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "PERMISSION_DENIED", $"Bluetooth connect permission required: {ex.Message}", 1, DateTimeOffset.UtcNow);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(10) : timeout);

        BluetoothSocket? activeSocket = null;
        var writeStarted = false;
        try
        {
            activeSocket = device.CreateRfcommSocketToServiceRecord(SppUuid);
            if (activeSocket is null)
                return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Could not allocate RFCOMM SPP socket.", 1, DateTimeOffset.UtcNow);

            var socketRef = activeSocket;
            using var cancelRegistration = cts.Token.Register(() =>
            {
                try { socketRef.Close(); } catch { /* interrupt blocking RFCOMM I/O on timeout/cancel */ }
            });

            await Task.Run(() => socketRef.Connect(), cts.Token);
            var stream = socketRef.OutputStream;
            if (stream is null)
                return new(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Bluetooth socket output stream unavailable.", 1, DateTimeOffset.UtcNow);

            writeStarted = true;
            // Write in small chunks so generic 80mm/58mm thermal printer buffers do not overflow.
            const int chunkSize = 512;
            for (var offset = 0; offset < payload.Length; offset += chunkSize)
            {
                cts.Token.ThrowIfCancellationRequested();
                var count = Math.Min(chunkSize, payload.Length - offset);
                await stream.WriteAsync(payload, offset, count, cts.Token);
            }
            await stream.FlushAsync(cts.Token);
            // Allow Bluetooth Classic SPP radio buffer to drain trailing feed/cut commands before close.
            await Task.Delay(150, CancellationToken.None);
            return new(ThermalPrintOutcomeStatus.Delivered, null, $"Delivered {payload.Length} ESC/POS bytes via Bluetooth SPP.", 1, DateTimeOffset.UtcNow);
        }
        catch (Java.Lang.SecurityException ex) when (!writeStarted)
        {
            return new(ThermalPrintOutcomeStatus.Failed, "PERMISSION_DENIED", $"Bluetooth permission denied: {ex.Message}", 1, DateTimeOffset.UtcNow);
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
            try { activeSocket?.Close(); } catch { /* ignore cleanup error */ }
            activeSocket?.Dispose();
        }
    }
}
#endif
