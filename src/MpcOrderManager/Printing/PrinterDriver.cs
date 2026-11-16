using System.ComponentModel;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Xml.Linq;

namespace MpcOrderManager.Printing;

/// <summary>
/// Talks to the printer driver through PrintTicket (prntvpt.dll) and DEVMODE (winspool.drv).
/// Every PrintTicket call opens its own provider because the provider handle is thread-bound.
/// </summary>
internal static class PrinterDriver
{
    // Scope value 2 is the one whose tickets carry job-level features (duplex, collate, binding) on this driver;
    // 1 and 3 drop them.
    private const int JobScope = 2;
    private const int DmOutBuffer = 2;
    private const int DmInPrompt = 4;
    private const int DmInBuffer = 8;
    private const int IdOk = 1;
    private const int IdCancel = 2;
    private const int DevModeSizeOffset = 68;
    private const int DevModeDriverExtraOffset = 70;

    [DllImport("prntvpt.dll", CharSet = CharSet.Unicode)]
    private static extern int PTOpenProvider(string printerName, int maxVersion, out IntPtr provider);

    [DllImport("prntvpt.dll")]
    private static extern int PTCloseProvider(IntPtr provider);

    [DllImport("prntvpt.dll")]
    private static extern int PTGetPrintCapabilities(IntPtr provider, IStream printTicket, IStream capabilities, out IntPtr errorBstr);

    [DllImport("prntvpt.dll")]
    private static extern int PTMergeAndValidatePrintTicket(IntPtr provider, IStream baseTicket, IStream deltaTicket, int scope, IStream result, out IntPtr errorBstr);

    [DllImport("prntvpt.dll")]
    private static extern int PTConvertPrintTicketToDevMode(IntPtr provider, IStream ticket, int baseDevmodeType, int scope, out uint cbDevmode, out IntPtr devmode, out IntPtr errorBstr);

    [DllImport("prntvpt.dll")]
    private static extern int PTConvertDevModeToPrintTicket(IntPtr provider, uint cbDevmode, IntPtr devmode, int scope, IStream ticket);

    [DllImport("prntvpt.dll")]
    private static extern int PTReleaseMemory(IntPtr buffer);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinterW(string name, out IntPtr handle, IntPtr defaults);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int DocumentPropertiesW(IntPtr hwnd, IntPtr printer, string deviceName, IntPtr devModeOut, IntPtr devModeIn, int mode);

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(IntPtr hGlobal, bool deleteOnRelease, out IStream stream);

    public static (IReadOnlyList<string> Printers, string? DefaultPrinter) GetPrinters()
    {
        var printers = PrinterSettings.InstalledPrinters.Cast<string>().ToList();
        var settings = new PrinterSettings();
        return (printers, settings.IsValid ? settings.PrinterName : null);
    }

    public static string GetDefaultTicket(string printer)
    {
        var handle = OpenPrinterHandle(printer);
        var devMode = IntPtr.Zero;
        try
        {
            var size = DocumentPropertiesW(IntPtr.Zero, handle, printer, IntPtr.Zero, IntPtr.Zero, 0);
            if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Printer \"{printer}\" did not report its default settings.");
            devMode = Marshal.AllocHGlobal(size);
            if (DocumentPropertiesW(IntPtr.Zero, handle, printer, devMode, IntPtr.Zero, DmOutBuffer) != IdOk)
                throw new InvalidOperationException($"Printer \"{printer}\" did not return its default settings.");
            return DevModeToTicket(printer, devMode);
        }
        finally
        {
            if (devMode != IntPtr.Zero) Marshal.FreeHGlobal(devMode);
            ClosePrinter(handle);
        }
    }

    public static string GetCapabilities(string printer, string ticket) => WithProvider(printer, provider =>
    {
        using var ticketStream = new StreamHolder(ticket);
        using var result = new StreamHolder();
        var hr = PTGetPrintCapabilities(provider, ticketStream.Stream, result.Stream, out var error);
        Check(hr, error, "Reading printer capabilities");
        return result.ReadXml();
    });

    public static string MergeAndValidate(string printer, string baseTicket, string deltaTicket) => WithProvider(printer, provider =>
    {
        using var baseStream = new StreamHolder(baseTicket);
        using var deltaStream = new StreamHolder(deltaTicket);
        using var result = new StreamHolder();
        var hr = PTMergeAndValidatePrintTicket(provider, baseStream.Stream, deltaStream.Stream, JobScope, result.Stream, out var error);
        Check(hr, error, "Validating printer settings");
        return result.ReadXml();
    });

    public static byte[] ToDevMode(string printer, string ticket) => WithProvider(printer, provider =>
    {
        var devMode = TicketToDevMode(provider, ticket, out var size);
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(devMode, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            PTReleaseMemory(devMode);
        }
    });

    /// <summary>Converts a full DEVMODE (public + private part) back into a PrintTicket.</summary>
    public static string FromDevMode(string printer, byte[] devMode)
    {
        var buffer = Marshal.AllocHGlobal(devMode.Length);
        try
        {
            Marshal.Copy(devMode, 0, buffer, devMode.Length);
            return DevModeToTicket(printer, buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Opens the driver's own preferences window. Returns the new ticket, or null if cancelled.</summary>
    public static string? ShowPreferences(nint ownerHwnd, string printer, string ticket)
    {
        var handle = OpenPrinterHandle(printer);
        var input = IntPtr.Zero;
        var output = IntPtr.Zero;
        try
        {
            var size = DocumentPropertiesW(IntPtr.Zero, handle, printer, IntPtr.Zero, IntPtr.Zero, 0);
            if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Printer \"{printer}\" has no preferences window.");
            output = Marshal.AllocHGlobal(size);

            input = WithProvider(printer, provider => TicketToDevMode(provider, ticket, out _));
            var result = DocumentPropertiesW(ownerHwnd, handle, printer, output, input, DmInBuffer | DmInPrompt | DmOutBuffer);
            if (result == IdCancel) return null;
            if (result != IdOk) throw new Win32Exception(Marshal.GetLastWin32Error(), "The printer preferences window failed.");
            return DevModeToTicket(printer, output);
        }
        finally
        {
            if (input != IntPtr.Zero) PTReleaseMemory(input);
            if (output != IntPtr.Zero) Marshal.FreeHGlobal(output);
            ClosePrinter(handle);
        }
    }

    private static IntPtr TicketToDevMode(IntPtr provider, string ticket, out uint size)
    {
        using var stream = new StreamHolder(ticket);
        var hr = PTConvertPrintTicketToDevMode(provider, stream.Stream, 0, JobScope, out size, out var devMode, out var error);
        Check(hr, error, "Applying printer settings");
        return devMode;
    }

    private static string DevModeToTicket(string printer, IntPtr devMode) => WithProvider(printer, provider =>
    {
        using var result = new StreamHolder();
        var size = (uint)(Marshal.ReadInt16(devMode, DevModeSizeOffset) + Marshal.ReadInt16(devMode, DevModeDriverExtraOffset));
        var hr = PTConvertDevModeToPrintTicket(provider, size, devMode, JobScope, result.Stream);
        Check(hr, IntPtr.Zero, "Reading printer settings");
        return result.ReadXml();
    });

    private static T WithProvider<T>(string printer, Func<IntPtr, T> action)
    {
        Check(PTOpenProvider(printer, 1, out var provider), IntPtr.Zero, $"Opening printer \"{printer}\"");
        try
        {
            return action(provider);
        }
        finally
        {
            PTCloseProvider(provider);
        }
    }

    private static IntPtr OpenPrinterHandle(string printer)
    {
        if (!OpenPrinterW(printer, out var handle, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open printer \"{printer}\".");
        return handle;
    }

    // Success codes S_PT_NO_CONFLICT (0x40001) and S_PT_CONFLICT_RESOLVED (0x40002) are positive.
    private static void Check(int hr, IntPtr errorBstr, string operation)
    {
        string? message = null;
        if (errorBstr != IntPtr.Zero)
        {
            message = Marshal.PtrToStringBSTR(errorBstr);
            Marshal.FreeBSTR(errorBstr);
        }

        if (hr >= 0) return;
        throw new InvalidOperationException(
            $"{operation} failed: {(string.IsNullOrWhiteSpace(message) ? Marshal.GetExceptionForHR(hr)?.Message : message)}");
    }

    private sealed class StreamHolder : IDisposable
    {
        public IStream Stream { get; }

        public StreamHolder(string? xml = null)
        {
            Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(IntPtr.Zero, true, out var stream));
            Stream = stream;
            if (xml is null) return;
            var bytes = Encoding.UTF8.GetBytes(xml);
            Stream.Write(bytes, bytes.Length, IntPtr.Zero);
            Stream.Seek(0, 0, IntPtr.Zero);
        }

        /// <summary>Reads the stream as XML, normalising encoding and dropping the declaration.</summary>
        public string ReadXml()
        {
            Stream.Seek(0, 0, IntPtr.Zero);
            Stream.Stat(out var stat, 1);
            var bytes = new byte[stat.cbSize];
            Stream.Read(bytes, bytes.Length, IntPtr.Zero);
            return XDocument.Load(new MemoryStream(bytes)).ToString(SaveOptions.DisableFormatting);
        }

        public void Dispose() => Marshal.ReleaseComObject(Stream);
    }
}
