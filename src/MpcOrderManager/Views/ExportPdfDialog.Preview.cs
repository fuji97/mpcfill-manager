using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Autofill;
using MpcOrderManager.Services;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace MpcOrderManager.Views;

public sealed partial class ExportPdfDialog
{
    private IReadOnlyList<PrintPdfPage> _pages = [];
    private PrintPreviewPage[] _previewPages = [];
    private HashSet<int> _selectedPages = [];
    private bool _selectionValid;
    private bool _selectionReset;
    private CancellationTokenSource? _previewCancellation;
    private PdfDocument? _previewDocument;
    private IRandomAccessStream? _previewStream;
    private readonly SemaphoreSlim _renderGate = new(1);

    internal IReadOnlySet<int> SelectedPages => _selectedPages;

    private void QueuePreview(bool focusBack = false)
    {
        if (!_isLoaded) return;
        UpdateSummaries();
        var options = PreviewOptions();
        var pages = PdfPageSelection.GetPages(_order.Quantity, options);
        var focusedIndex = Math.Clamp(PreviewPages.SelectedIndex, 0, Math.Max(0, pages.Count - 1));
        if (focusBack && pages.Count > 0 && !pages[focusedIndex].IsBack)
        {
            var sheet = pages[focusedIndex].Sheet;
            foreach (var page in pages)
            {
                if (!page.IsBack || page.Sheet != sheet) continue;
                focusedIndex = page.Number - 1;
                break;
            }
        }
        CancelPreview();
        _previewCancellation = new CancellationTokenSource();

        // Page numbers can refer to different sheets/sides after a layout change.
        if (!_pages.SequenceEqual(pages) && !AllPages && _pages.Count != 0)
        {
            _selectionReset = !string.IsNullOrWhiteSpace(PageRangeBox.Text);
            Quietly(() => PageRangeBox.Text = "");
        }
        _pages = pages;
        _previewPages = pages.Select(page => new PrintPreviewPage(page)).ToArray();
        PreviewPages.ItemsSource = _previewPages;
        if (_previewPages.Length != 0) FocusPreviewPage(focusedIndex);
        UpdatePageSelection();

        var layout = PdfExporter.GetLayout(options);
        PreviewSummary.Text = $"{(options.Type == PdfExportType.Normal ? "Normal" : "Silhouette")} · "
            + $"{layout.PageWidthMm:0.#} × {layout.PageHeightMm:0.#} mm · {layout.CardsPerSheet} cards per sheet"
            + (options.TestSheet ? " · cut test" : "")
            + (IsPrintSelected && _colorMode == ColorCorrectionMode.Driver ? " · approximate driver color" : "");
        PreviewLoadingPanel.Visibility = Visibility.Visible;
        PreviewProgress.IsActive = true;
        PreviewError.IsOpen = false;
        _ = LoadPreviewAsync(options, _previewPages, _previewCancellation.Token);
    }

    private bool AllPages => PageRangeBox.Text.Trim().Equals("All", StringComparison.OrdinalIgnoreCase);

    private void OnPageRangeChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoaded || _updatingControls) return;
        _selectionReset &= string.IsNullOrWhiteSpace(PageRangeBox.Text);
        UpdatePageSelection();
    }

    private void OnSelectAllPages(object sender, RoutedEventArgs e) => PageRangeBox.Text = "All";

    private void OnPreviousPreviewPage(object sender, RoutedEventArgs e) => FocusPreviewPage(PreviewPages.SelectedIndex - 1);
    private void OnNextPreviewPage(object sender, RoutedEventArgs e) => FocusPreviewPage(PreviewPages.SelectedIndex + 1);

    private void FocusPreviewPage(int index)
    {
        if (index < 0 || index >= _previewPages.Length) return;
        PreviewPages.SelectedIndex = index;
        PreviewPages.ScrollIntoView(_previewPages[index]);
    }

    private void OnPageIncluded(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PrintPreviewPage page } check) return;
        PreviewPages.SelectedItem = page;
        if (check.IsChecked == true) _selectedPages.Add(page.Page.Number);
        else _selectedPages.Remove(page.Page.Number);
        PageRangeBox.Text = _selectedPages.Count == _pages.Count
            ? "All"
            : string.Join(", ", _selectedPages.Order());
    }

    private void UpdatePageSelection()
    {
        int[] numbers = [];
        var all = AllPages;
        var parsed = all || PdfPageSelection.TryParse(PageRangeBox.Text, _pages.Count, out numbers);
        _selectedPages = all ? _pages.Select(page => page.Number).ToHashSet() : numbers.ToHashSet();
        foreach (var page in _previewPages)
            page.Included = _selectedPages.Contains(page.Page.Number);

        var missing = parsed && IsPrintSelected && CurrentFlow == PrintFlow.AutomaticTwoSided
            ? PdfPageSelection.MissingDuplexPages(_pages, _selectedPages)
            : [];
        _selectionValid = parsed && _selectedPages.Count > 0 && missing.Count == 0;
        PageSelectionStatus.Text = !parsed ? $"Enter pages from 1 to {_pages.Count}, such as 1, 3–5."
            : _selectedPages.Count == 0 ? (_selectionReset ? "Page numbers changed. Choose pages again." : "Select at least one page.")
            : missing.Count != 0 ? $"Automatic two-sided needs both sides. Also select: {string.Join(", ", missing)}."
            : $"{_selectedPages.Count} of {_pages.Count} pages selected";
        UpdatePrimaryEnabled();
    }

    private async Task LoadPreviewAsync(PrintPdfOptions options, PrintPreviewPage[] pages, CancellationToken token)
    {
        string? path = null;
        IRandomAccessStream? stream = null;
        try
        {
            await Task.Delay(180, token);
            path = Path.Combine(Path.GetTempPath(), $"mpc-pdf-preview-{Guid.NewGuid():N}.pdf");
            await new PdfExporter().ExportAsync(_order, path, options, _imageSource, cancellationToken: token);
            token.ThrowIfCancellationRequested();

            // Hold the seekable file for on-demand detailed previews without keeping the PDF in RAM.
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, FileOptions.DeleteOnClose).AsRandomAccessStream();
            var document = await PdfDocument.LoadFromStreamAsync(stream);
            token.ThrowIfCancellationRequested();
            _previewStream = stream;
            _previewDocument = document;
            stream = null;
            if (PreviewPages.SelectedItem is PrintPreviewPage focused) await ShowFocusedPageAsync(focused, token);

            foreach (var page in pages)
                page.Thumbnail = await RenderPreviewPageAsync(document, page.Page.Number, 112, token);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                PreviewError.Message = ex.Message;
                PreviewError.IsOpen = true;
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                PreviewLoadingPanel.Visibility = Visibility.Collapsed;
                PreviewProgress.IsActive = false;
            }
            stream?.Dispose();
            if (path is not null)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private async void OnPreviewPageChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = PreviewPages.SelectedIndex;
        PreviousPreviewPage.IsEnabled = index > 0;
        NextPreviewPage.IsEnabled = index >= 0 && index < _previewPages.Length - 1;
        if (PreviewPages.SelectedItem is not PrintPreviewPage page) return;
        PreviewPageTitle.Text = page.Title;
        PreviewImage.Source = page.Thumbnail;
        if (_previewDocument is not null && _previewCancellation is { } cancellation)
            await ShowFocusedPageAsync(page, cancellation.Token);
    }

    private async Task ShowFocusedPageAsync(PrintPreviewPage page, CancellationToken token)
    {
        try
        {
            var bitmap = await RenderPreviewPageAsync(_previewDocument!, page.Page.Number, 900, token, focused: page);
            if (bitmap is not null && ReferenceEquals(PreviewPages.SelectedItem, page)) PreviewImage.Source = bitmap;
            if (!token.IsCancellationRequested)
            {
                PreviewLoadingPanel.Visibility = Visibility.Collapsed;
                PreviewProgress.IsActive = false;
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                PreviewLoadingPanel.Visibility = Visibility.Collapsed;
                PreviewProgress.IsActive = false;
                PreviewError.Message = ex.Message;
                PreviewError.IsOpen = true;
            }
        }
    }

    private async Task<BitmapImage?> RenderPreviewPageAsync(PdfDocument document, int number, uint width,
        CancellationToken token, PrintPreviewPage? focused = null)
    {
        await _renderGate.WaitAsync(token);
        try
        {
            if (focused is not null && !ReferenceEquals(PreviewPages.SelectedItem, focused)) return null;
            using var page = document.GetPage((uint)(number - 1));
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = width });
            token.ThrowIfCancellationRequested();
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            token.ThrowIfCancellationRequested();
            return bitmap;
        }
        finally { _renderGate.Release(); }
    }

    private void CancelPreview()
    {
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
        _previewDocument = null;
        if (_previewStream is { } stream) _ = DisposePreviewStreamAsync(stream);
        _previewStream = null;
    }

    private async Task DisposePreviewStreamAsync(IRandomAccessStream stream)
    {
        await _renderGate.WaitAsync();
        try { stream.Dispose(); }
        finally { _renderGate.Release(); }
    }
}

public sealed partial class PrintPreviewPage(PrintPdfPage page) : ObservableObject
{
    public PrintPdfPage Page { get; } = page;
    public string Label => $"{Page.Number} · {(Page.IsBack ? "Back" : "Front")} {Page.Sheet}";
    public string Title => $"Page {Page.Number} · Sheet {Page.Sheet} {(Page.IsBack ? "back" : "front")}";
    public string IncludeLabel => $"Include page {Page.Number}";

    [ObservableProperty] public partial bool Included { get; set; }
    [ObservableProperty] public partial BitmapImage? Thumbnail { get; set; }
}
