using System.Runtime.InteropServices;

namespace Cafe.Printing;

/// <summary>
/// Brand-independent Windows RAW ESC/POS spooler transport via winspool.drv
/// (supports Bluetooth-COM, USB, or LAN 80mm/58mm thermal printers installed as Windows raw queues).
/// Explicitly separates pre-write spooler open errors (Failed) from partial/mid-write failures (Uncertain).
/// </summary>
public sealed class WindowsRawPrinterTransport : IThermalPrinterTransport
{
    public string TransportKind => "WindowsQueue";
    private const uint PRINTER_ENUM_LOCAL = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFO
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pDocName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pOutputFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string pDataType;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTER_INFO_1
    {
        public uint Flags;
        public IntPtr pDescription;
        public IntPtr pName;
        public IntPtr pComment;
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr pPrinterEnum, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int StartDocPrinter(IntPtr hPrinter, int level, ref DOCINFO di);

    [DllImport("winspool.drv", EntryPoint = "EndDocPrinter", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "StartPagePrinter", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "EndPagePrinter", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "WritePrinter", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, byte[] pBytes, int dwCount, out int dwWritten);

    [DllImport("winspool.drv", EntryPoint = "AbortPrinter", SetLastError = true)]
    private static extern bool AbortPrinter(IntPtr hPrinter);

    public Task<IReadOnlyList<ThermalPrinterDevice>> DiscoverPairedAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult<IReadOnlyList<ThermalPrinterDevice>>(Array.Empty<ThermalPrinterDevice>());

        return Task.Run<IReadOnlyList<ThermalPrinterDevice>>(() =>
        {
            const uint flags = PRINTER_ENUM_LOCAL;
            EnumPrinters(flags, null, 1, IntPtr.Zero, 0, out var needed, out _);
            if (needed == 0) return Array.Empty<ThermalPrinterDevice>();
            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumPrinters(flags, null, 1, buffer, needed, out _, out var count) || count == 0)
                    return Array.Empty<ThermalPrinterDevice>();
                var list = new List<ThermalPrinterDevice>((int)count);
                var stride = Marshal.SizeOf<PRINTER_INFO_1>();
                for (var i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<PRINTER_INFO_1>(IntPtr.Add(buffer, i * stride));
                    var name = Marshal.PtrToStringUni(info.pName);
                    if (NativePrintBridgeGuard.IsSafePrinterAddress(name))
                        list.Add(new ThermalPrinterDevice(name!.Trim(), name.Trim(), TransportKind, true));
                }
                return list.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }, ct);
    }

    public async Task<ThermalPrintResult> SendEscPosAsync(ThermalPrinterTarget target, byte[] payload, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "UNSUPPORTED_OS", "WindowsRawPrinterTransport requires Windows.", 1, DateTimeOffset.UtcNow);
        if (target is null || !NativePrintBridgeGuard.IsSafePrinterAddress(target.Address))
            return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "INVALID_PRINTER", "Remote UNC paths and invalid printer queue names are rejected.", 1, DateTimeOffset.UtcNow);

        var writeStarted = 0;
        var effectiveTimeout = timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(10) : timeout;

        var spoolTask = Task.Run(() =>
        {
            if (!OpenPrinter(target.Address.Trim(), out var handle, IntPtr.Zero) || handle == IntPtr.Zero)
                return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", $"Unable to open Windows printer queue '{target.Address}' (Win32 {Marshal.GetLastWin32Error()}).", 1, DateTimeOffset.UtcNow);

            var docStarted = false;
            var pageStarted = false;
            try
            {
                var doc = new DOCINFO { pDocName = "Cafe ERP Non-Fiscal Receipt", pOutputFile = null, pDataType = "RAW" };
                if (StartDocPrinter(handle, 1, ref doc) == 0)
                    return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", $"StartDocPrinter failed (Win32 {Marshal.GetLastWin32Error()}).", 1, DateTimeOffset.UtcNow);
                docStarted = true;

                if (!StartPagePrinter(handle))
                    return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", $"StartPagePrinter failed (Win32 {Marshal.GetLastWin32Error()}).", 1, DateTimeOffset.UtcNow);
                pageStarted = true;

                Interlocked.Exchange(ref writeStarted, 1);
                if (!WritePrinter(handle, payload, payload.Length, out var written) || written != payload.Length)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (written == 0)
                    {
                        AbortPrinter(handle);
                        pageStarted = false;
                        docStarted = false;
                        return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "WRITE_FAILED", $"WritePrinter wrote 0/{payload.Length} bytes and aborted spool job (Win32 {err}).", 1, DateTimeOffset.UtcNow);
                    }
                    return new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED", $"WritePrinter wrote {written}/{payload.Length} bytes (Win32 {err}); verify paper copy before retrying.", 1, DateTimeOffset.UtcNow);
                }

                pageStarted = false;
                if (!EndPagePrinter(handle))
                    return new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "END_PAGE_FAILED", $"EndPagePrinter failed after writing {written} bytes (Win32 {Marshal.GetLastWin32Error()}); verify paper copy before retrying.", 1, DateTimeOffset.UtcNow);

                docStarted = false;
                if (!EndDocPrinter(handle))
                    return new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "END_DOC_FAILED", $"EndDocPrinter failed after writing {written} bytes (Win32 {Marshal.GetLastWin32Error()}); verify paper copy before retrying.", 1, DateTimeOffset.UtcNow);

                return new ThermalPrintResult(ThermalPrintOutcomeStatus.Delivered, null, $"Delivered {written} ESC/POS bytes to Windows RAW queue.", 1, DateTimeOffset.UtcNow);
            }
            catch (Exception ex) when (Volatile.Read(ref writeStarted) == 0)
            {
                return new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", ex.Message, 1, DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                return new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "WRITE_INTERRUPTED", ex.Message, 1, DateTimeOffset.UtcNow);
            }
            finally
            {
                if (pageStarted) EndPagePrinter(handle);
                if (docStarted) EndDocPrinter(handle);
                ClosePrinter(handle);
            }
        }, CancellationToken.None);

        var delayTask = Task.Delay(effectiveTimeout, ct);
        var finished = await Task.WhenAny(spoolTask, delayTask);
        if (finished == spoolTask)
            return await spoolTask;

        ct.ThrowIfCancellationRequested();
        return Volatile.Read(ref writeStarted) == 1
            ? new ThermalPrintResult(ThermalPrintOutcomeStatus.Uncertain, "TIMEOUT", "Windows RAW spooler timed out after write started; verify paper copy before retrying.", 1, DateTimeOffset.UtcNow)
            : new ThermalPrintResult(ThermalPrintOutcomeStatus.Failed, "CONNECT_FAILED", "Windows RAW spooler open/start timed out.", 1, DateTimeOffset.UtcNow);
    }
}
