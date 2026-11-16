using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using MpcOrderManager.Services;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MpcOrderManager.Printing;

/// <summary>Renders PDF pages and prints them at exact physical size through GDI.</summary>
internal static class PdfPrinting
{
    // The exporter embeds source images at full resolution; 600 DPI keeps that detail.
    private const int PrintDpi = 600;
    private const uint GmemMoveable = 2;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr handle);

    private sealed record RenderedPage(string PngPath, int WidthHundredths, int HeightHundredths);

    public static async Task PrintAsync(string pdfPath, string printerName, byte[] devMode, int firstPage, int pageCount,
        string jobName, IProgress<string> progress, CancellationToken cancellationToken = default)
    {
        using var temp = new ScopedTempDirectory("pdf-print");
        var file = await StorageFile.GetFileFromPathAsync(pdfPath);
        var document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);

        var pages = new List<RenderedPage>(pageCount);
        for (var i = 0; i < pageCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report($"Rendering page {i + 1}/{pageCount} for printing…");
            using var page = document.GetPage((uint)(firstPage + i));
            var options = new Windows.Data.Pdf.PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Round(page.Size.Width / 96 * PrintDpi),
                DestinationHeight = (uint)Math.Round(page.Size.Height / 96 * PrintDpi),
            };
            var pngPath = Path.Combine(temp.Path, $"page-{i}.png");
            using (var stream = new InMemoryRandomAccessStream())
            {
                await page.RenderToStreamAsync(stream, options);
                stream.Seek(0);
                var bytes = new byte[stream.Size];
                using var reader = new DataReader(stream);
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
                await File.WriteAllBytesAsync(pngPath, bytes, cancellationToken);
            }

            pages.Add(new RenderedPage(pngPath,
                (int)Math.Round(page.Size.Width / 96 * 100),
                (int)Math.Round(page.Size.Height / 96 * 100)));
        }

        await Task.Run(() => PrintPages(pages, printerName, devMode, jobName, progress, cancellationToken), CancellationToken.None);
    }

    private static void PrintPages(IReadOnlyList<RenderedPage> pages, string printerName, byte[] devMode,
        string jobName, IProgress<string> progress, CancellationToken cancellationToken)
    {
        var handle = GlobalAlloc(GmemMoveable, (UIntPtr)devMode.Length);
        if (handle == IntPtr.Zero) throw new OutOfMemoryException("Could not allocate the printer settings.");
        try
        {
            var locked = GlobalLock(handle);
            Marshal.Copy(devMode, 0, locked, devMode.Length);
            GlobalUnlock(handle);

            using var doc = new PrintDocument
            {
                DocumentName = jobName,
                PrintController = new StandardPrintController(),
                OriginAtMargins = false,
            };
            doc.PrinterSettings.PrinterName = printerName;
            doc.PrinterSettings.SetHdevmode(handle);
            doc.DefaultPageSettings.SetHdevmode(handle);

            var index = 0;
            doc.PrintPage += (_, e) =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    e.Cancel = true;
                    return;
                }

                progress.Report($"Sending page {index + 1}/{pages.Count} to {printerName}…");
                var rendered = pages[index];
                using var image = Image.FromFile(rendered.PngPath);
                var graphics = e.Graphics!;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                // Default page unit is 1/100 inch with the origin at the printable-area corner.
                graphics.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
                graphics.DrawImage(image, 0, 0, rendered.WidthHundredths, rendered.HeightHundredths);
                e.HasMorePages = ++index < pages.Count;
            };
            doc.Print();
        }
        finally
        {
            GlobalFree(handle);
        }
    }
}
