using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Printing;
using MpcOrderManager.Services;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MpcOrderManager.Views;

/// <summary>Type-driven PDF settings with a rendered preview of the first output page.</summary>
public sealed partial class ExportPdfDialog : ContentDialog
{
    private readonly MpcOrder _order;
    private readonly IAutofillImageSource _imageSource;
    private CancellationTokenSource? _previewCancellation;
    private bool _isLoaded;
    private int _previewVersion;

    private readonly nint _ownerHwnd;
    private readonly PrintSettingsStore _printStore = new();
    private SavedPrintSettings _saved = SavedPrintSettings.Empty;
    private string? _printerName;
    private string? _ticket;
    private IReadOnlyList<PrinterFeature> _capabilities = [];
    private int _printerVersion;

    public ExportPdfDialog(MpcOrder order, IAutofillImageSource imageSource, nint ownerHwnd)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(imageSource);
        _order = order;
        _imageSource = imageSource;
        _ownerHwnd = ownerHwnd;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public PrintPdfOptions Options => BuildOptions();

    /// <summary>The printer chosen in the dialog; null until its settings have loaded.</summary>
    public string? PrinterName => _printerName;

    /// <summary>The validated PrintTicket XML for <see cref="PrinterName"/>.</summary>
    public string? PrintTicket => _ticket;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        UpdateSettingsPanels();
        UpdateBackControls();
        QueuePreview();
        _ = LoadPrintersAsync();
    }

    private void OnExportTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NormalSettingsPanel is null) return;
        UpdateSettingsPanels();
        SyncDuplexSelection();
        QueuePreview();
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e) => QueuePreview();

    private void OnBacksChanged(object sender, SelectionChangedEventArgs e)
    {
        // Controls declared later in the XAML may still be unassigned during InitializeComponent.
        if (NormalUpsideDownBox is null || SilhouetteReverseBackOrderBox is null) return;
        UpdateBackControls();
        SyncDuplexSelection();
        QueuePreview();
    }

    private void OnBackLayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NormalUpsideDownBox is null || SilhouetteReverseBackOrderBox is null) return;
        SyncDuplexSelection();
        QueuePreview();
    }

    private async Task LoadPrintersAsync()
    {
        _saved = _printStore.Load();
        try
        {
            var (printers, defaultPrinter) = await Task.Run(PrinterDriver.GetPrinters);
            PrinterBox.ItemsSource = printers;
            if (printers.Count == 0)
            {
                ShowPrinterError("No printers are installed.");
                return;
            }

            PrinterBox.SelectedItem =
                printers.FirstOrDefault(p => string.Equals(p, _saved.LastPrinter, StringComparison.OrdinalIgnoreCase))
                ?? (defaultPrinter is not null ? printers.FirstOrDefault(p => p == defaultPrinter) : null)
                ?? printers[0];
        }
        catch (Exception ex)
        {
            ShowPrinterError(ex.Message);
        }
    }

    private async void OnPrinterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PrinterBox.SelectedItem is not string printer) return;
        _ticket = null;
        _capabilities = [];
        RebuildFeatureControls();
        await UpdateTicketAsync(printer, () =>
            _saved.Tickets.TryGetValue(printer, out var saved) ? ValidateOrDefault(printer, saved) : PrinterDriver.GetDefaultTicket(printer),
            syncDuplex: true);
    }

    private static string ValidateOrDefault(string printer, string saved)
    {
        try
        {
            return PrinterDriver.MergeAndValidate(printer, saved, PrintTicketXml.BuildDelta(new Dictionary<XName, XName>()));
        }
        catch (InvalidOperationException)
        {
            return PrinterDriver.GetDefaultTicket(printer);
        }
    }

    private async Task ApplySelectionAsync(XName feature, XName option)
    {
        var printer = _printerName!;
        var baseTicket = _ticket!;
        await UpdateTicketAsync(printer, () => PrinterDriver.MergeAndValidate(
            printer, baseTicket, PrintTicketXml.BuildDelta(new Dictionary<XName, XName> { [feature] = option })));
    }

    /// <summary>Runs a driver call off the UI thread, then adopts its ticket and refreshes the controls.</summary>
    private async Task UpdateTicketAsync(string printer, Func<string> produceTicket, bool syncDuplex = false)
    {
        var version = ++_printerVersion;
        PrinterProgress.IsActive = true;
        SetFeaturesEnabled(false);
        PrinterPreferencesButton.IsEnabled = false;
        IsSecondaryButtonEnabled = false;
        PrinterError.IsOpen = false;

        try
        {
            var (ticket, capabilities) = await Task.Run(() =>
            {
                var produced = produceTicket();
                return (produced, PrintTicketXml.ParseCapabilities(PrinterDriver.GetCapabilities(printer, produced)));
            });
            if (version != _printerVersion) return;

            _printerName = printer;
            _ticket = ticket;
            _capabilities = capabilities;
            _saved.Tickets[printer] = ticket;
            _printStore.Save(_saved with { LastPrinter = printer });
        }
        catch (Exception ex)
        {
            if (version != _printerVersion) return;
            ShowPrinterError(ex.Message);
        }

        // On failure the previous ticket (if any) stays in force and the controls show it again.
        RebuildFeatureControls();
        PrinterProgress.IsActive = false;
        IsSecondaryButtonEnabled = PrinterPreferencesButton.IsEnabled = _ticket is not null;
        if (syncDuplex) SyncDuplexSelection();
    }

    private void ShowPrinterError(string message)
    {
        PrinterError.Message = message;
        PrinterError.IsOpen = true;
    }

    private void RebuildFeatureControls()
    {
        PrinterFeaturesPanel.Children.Clear();
        if (_ticket is null) return;

        var selections = PrintTicketXml.ReadSelections(_ticket);
        foreach (var feature in PrintTicketXml.UserEditable(_capabilities))
        {
            var selected = selections.TryGetValue(feature.Name, out var option)
                ? feature.Options.ToList().FindIndex(o => o.Name == option)
                : -1;
            var combo = new ComboBox
            {
                Header = feature.DisplayName,
                ItemsSource = feature.Options.Select(o => o.DisplayName).ToList(),
                SelectedIndex = selected,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Tag = feature,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(combo, feature.DisplayName);
            // Attached after the initial selection so building the controls never counts as a user change.
            combo.SelectionChanged += OnFeatureChanged;
            PrinterFeaturesPanel.Children.Add(combo);
        }
    }

    private async void OnFeatureChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (combo.SelectedIndex < 0 || _ticket is null || combo.Tag is not PrinterFeature feature) return;

        var option = feature.Options[combo.SelectedIndex].Name;
        if (PrintTicketXml.ReadSelections(_ticket).TryGetValue(feature.Name, out var current) && current == option) return;
        await ApplySelectionAsync(feature.Name, option);
    }

    private async void OnPrinterPreferences(object sender, RoutedEventArgs e)
    {
        if (_printerName is null || _ticket is null) return;
        var printer = _printerName;
        try
        {
            var edited = PrinterDriver.ShowPreferences(_ownerHwnd, printer, _ticket);
            if (edited is null) return;
            await UpdateTicketAsync(printer, () => ValidateOrDefault(printer, edited));
        }
        catch (Exception ex)
        {
            ShowPrinterError(ex.Message);
        }
    }

    private void SetFeaturesEnabled(bool enabled)
    {
        foreach (var combo in PrinterFeaturesPanel.Children.OfType<ComboBox>()) combo.IsEnabled = enabled;
    }

    /// <summary>Two-sided printing follows the PDF: only alternated mirrored backs need the driver's duplex.</summary>
    private void SyncDuplexSelection()
    {
        if (_ticket is null || _printerName is null) return;
        var duplex = _capabilities.FirstOrDefault(f => f.Name == PrintTicketXml.Duplex);
        if (duplex is null) return;

        var options = BuildOptions();
        var target = options.Backs == PdfBackPlacement.Alternated && options.BackLayout == PdfBackLayout.Mirrored
            ? PrintTicketXml.Psk + "TwoSidedLongEdge"
            : PrintTicketXml.Psk + "OneSided";
        if (duplex.Options.All(o => o.Name != target)) return;
        if (PrintTicketXml.ReadSelections(_ticket).TryGetValue(PrintTicketXml.Duplex, out var current) && current == target) return;
        _ = ApplySelectionAsync(PrintTicketXml.Duplex, target);
    }

    private void UpdateBackControls()
    {
        UpdateBackControls(NormalBacksBox, NormalBackLayoutBox, NormalUpsideDownBox, NormalReverseBackOrderBox);
        UpdateBackControls(SilhouetteBacksBox, SilhouetteBackLayoutBox, SilhouetteUpsideDownBox, SilhouetteReverseBackOrderBox);

        static void UpdateBackControls(ComboBox backs, ComboBox layout, CheckBox upsideDown, CheckBox reverse)
        {
            var placement = (PdfBackPlacement)Math.Max(0, backs.SelectedIndex);
            var hasBacks = placement != PdfBackPlacement.None ? Visibility.Visible : Visibility.Collapsed;
            layout.Visibility = hasBacks;
            upsideDown.Visibility = hasBacks;
            reverse.Visibility = placement == PdfBackPlacement.AtEnd ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateSettingsPanels()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        NormalSettingsPanel.Visibility = silhouette ? Visibility.Collapsed : Visibility.Visible;
        SilhouetteSettingsPanel.Visibility = silhouette ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QueuePreview()
    {
        if (!_isLoaded) return;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var version = ++_previewVersion;
        _ = UpdatePreviewAsync(version, _previewCancellation.Token);
    }

    private async Task UpdatePreviewAsync(int version, CancellationToken token)
    {
        PreviewLoadingPanel.Visibility = Visibility.Visible;
        PreviewProgress.IsActive = true;
        PreviewError.IsOpen = false;
        PreviewImage.Source = null;
        string? temporaryPath = null;

        try
        {
            await Task.Delay(180, token);
            var options = BuildOptions();
            var layout = PdfExporter.GetLayout(options);
            var previewOrder = BuildPreviewOrder(layout.CardsPerSheet);
            temporaryPath = Path.Combine(Path.GetTempPath(), $"mpc-pdf-preview-{Guid.NewGuid():N}.pdf");
            await new PdfExporter().ExportAsync(previewOrder, temporaryPath, options, _imageSource,
                cancellationToken: token);

            var file = await StorageFile.GetFileFromPathAsync(temporaryPath);
            var document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            using var page = document.GetPage(0);
            using var stream = new InMemoryRandomAccessStream();
            var renderOptions = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 900 };
            await page.RenderToStreamAsync(stream, renderOptions);
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            token.ThrowIfCancellationRequested();
            if (version != _previewVersion) return;

            PreviewImage.Source = bitmap;
            var typeLabel = options.Type == PdfExportType.Silhouette ? "Silhouette" : "Normal";
            PreviewSummary.Text = $"{typeLabel} PDF · {layout.CardsPerSheet} cards per sheet · "
                + $"{layout.PageWidthMm:0.#} × {layout.PageHeightMm:0.#} mm"
                + options.Backs switch
                {
                    PdfBackPlacement.Alternated => " · backs alternated",
                    PdfBackPlacement.AtEnd => " · backs at the end",
                    _ => " · fronts only",
                }
                + (options.IncludeBacks && options.BackLayout == PdfBackLayout.Linear ? " · linear backs" : "");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (version != _previewVersion) return;
            PreviewError.Message = ex.Message;
            PreviewError.IsOpen = true;
            PreviewSummary.Text = "Change a setting to retry the preview.";
        }
        finally
        {
            if (version == _previewVersion)
            {
                PreviewProgress.IsActive = false;
                PreviewLoadingPanel.Visibility = Visibility.Collapsed;
            }

            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private PrintPdfOptions BuildOptions()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        var backs = (PdfBackPlacement)Math.Max(0, (silhouette ? SilhouetteBacksBox : NormalBacksBox).SelectedIndex);
        return new PrintPdfOptions(
            silhouette ? PdfExportType.Silhouette : PdfExportType.Normal,
            (silhouette ? SilhouettePaperBox.SelectedIndex : NormalPaperBox.SelectedIndex) == 1
                ? SilhouettePaperSize.Letter
                : SilhouettePaperSize.A4,
            RegistrationBox.SelectedIndex == 1
                ? SilhouetteRegistrationMarks.Four
                : SilhouetteRegistrationMarks.Three,
            backs,
            (silhouette ? SilhouetteUpsideDownBox : NormalUpsideDownBox).IsChecked == true,
            (silhouette ? SilhouetteReverseBackOrderBox : NormalReverseBackOrderBox).IsChecked == true,
            (silhouette ? SilhouetteBackLayoutBox : NormalBackLayoutBox).SelectedIndex == 1
                ? PdfBackLayout.Linear
                : PdfBackLayout.Mirrored);
    }

    private MpcOrder BuildPreviewOrder(int cardsPerSheet) => new()
    {
        CardbackId = _order.CardbackId,
        CardbackName = _order.CardbackName,
        CardbackQuery = _order.CardbackQuery,
        CustomCardbackImagePath = _order.CustomCardbackImagePath,
        Slots = _order.Slots.Take(cardsPerSheet).Select(slot => slot.Clone()).ToList(),
    };

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _isLoaded = false;
        _printerVersion++;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
    }
}
