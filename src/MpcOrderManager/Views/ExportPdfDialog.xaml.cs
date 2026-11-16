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

/// <summary>Card sheet settings, then either PDF back options or a print flow, with a preview of the first page.</summary>
public sealed partial class ExportPdfDialog : ContentDialog
{
    private const string CurrentDriverSettings = "Current driver settings";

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
    private string? _presetName;
    private IReadOnlyList<PrinterFeature> _capabilities = [];
    private int _printerVersion;
    // Set while code (not the user) changes the flow, preset or back-override controls.
    private bool _updatingControls;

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

    /// <summary>True when the primary button prints instead of saving a PDF.</summary>
    public bool IsPrintSelected => PrintOutputItem.IsSelected;

    /// <summary>The printer chosen in the dialog; null until its settings have loaded.</summary>
    public string? PrinterName => _printerName;

    /// <summary>The validated PrintTicket XML for <see cref="PrinterName"/>.</summary>
    public string? PrintTicket => _ticket;

    private PrintFlow CurrentFlow => FlowBox.SelectedIndex switch
    {
        0 => PrintFlow.FrontsOnly,
        1 => PrintFlow.AutomaticTwoSided,
        _ => PrintFlow.ManualTwoSided,
    };

    private void Quietly(Action action)
    {
        var previous = _updatingControls;
        _updatingControls = true;
        try { action(); }
        finally { _updatingControls = previous; }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _saved = _printStore.Load();
        Quietly(() =>
        {
            if (_saved.PrintSelected) PrintOutputItem.IsSelected = true;
            FlowBox.SelectedIndex = (int)_saved.LastFlow;
        });
        ApplyFlowDefaults();
        UpdateOutputPanels();
        UpdateSettingsPanels();
        UpdateBackControls();
        UpdateFlowDescription();
        QueuePreview();
        _ = LoadPrintersAsync();
    }

    private void OnOutputChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_isLoaded || _updatingControls) return;
        _saved = _saved with { PrintSelected = IsPrintSelected };
        _printStore.Save(_saved);
        UpdateOutputPanels();
        QueuePreview();
        if (IsPrintSelected) SyncFlowSelections();
    }

    private void UpdateOutputPanels()
    {
        PdfPanel.Visibility = IsPrintSelected ? Visibility.Collapsed : Visibility.Visible;
        PrintPanel.Visibility = IsPrintSelected ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButtonText = IsPrintSelected ? "Print" : "Save PDF…";
        UpdatePrimaryEnabled();
    }

    private void UpdatePrimaryEnabled() =>
        IsPrimaryButtonEnabled = !IsPrintSelected
            || (_ticket is not null && !PrinterProgress.IsActive && !FlowWarning.IsOpen);

    private void OnExportTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded) return;
        // Silhouette backs print upside-down by default; normal ones do not.
        PdfUpsideDownBox.IsChecked = ExportTypeBox.SelectedIndex == 1;
        ApplyFlowDefaults();
        UpdateSettingsPanels();
        SyncFlowSelections();
        QueuePreview();
    }

    private void OnFlowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _updatingControls) return;
        _saved = _saved with { LastFlow = CurrentFlow };
        _printStore.Save(_saved);
        ApplyFlowDefaults();
        UpdateBackControls();
        UpdateFlowDescription();
        SyncFlowSelections();
        QueuePreview();
    }

    /// <summary>Resets the print-side back overrides to what the current flow implies.</summary>
    private void ApplyFlowDefaults()
    {
        var options = SheetOptions().WithFlow(CurrentFlow);
        Quietly(() =>
        {
            PrintBackLayoutBox.SelectedIndex = (int)options.BackLayout;
            PrintUpsideDownBox.IsChecked = options.BacksUpsideDown;
            PrintReverseBackOrderBox.IsChecked = options.ReverseBackOrder;
        });
    }

    private void UpdateFlowDescription() =>
        FlowDescription.Text = CurrentFlow switch
        {
            PrintFlow.FrontsOnly =>
                "Prints the fronts only. Use it for cards without custom backs, or when you print the backs another way.",
            PrintFlow.AutomaticTwoSided =>
                "The printer turns each sheet over by itself. Use it when your paper goes through the printer's duplexer, usually plain paper of normal weight. Plain paper and the lower cassette are selected for you when the printer has them; on an Epson ET-8500 that is the only combination that prints two-sided automatically.",
            _ =>
                "Prints every front, then asks you to re-feed the sheets and prints every back. Use it for card stock, photo or glossy paper, the rear feed slot, or a printer without automatic two-sided printing. Works whether or not your driver prints in reverse order.",
        };

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingControls) return;
        QueuePreview();
    }

    private void OnBacksChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _updatingControls) return;
        UpdateBackControls();
        QueuePreview();
    }

    private async Task LoadPrintersAsync()
    {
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
        _presetName = _saved.LastPresets.GetValueOrDefault(printer);
        RebuildFeatureControls();
        await UpdateTicketAsync(printer, () =>
            _saved.Tickets.TryGetValue(printer, out var saved) ? ValidateOrDefault(printer, saved) : PrinterDriver.GetDefaultTicket(printer),
            syncFlow: true);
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
    private async Task UpdateTicketAsync(string printer, Func<string> produceTicket, bool syncFlow = false)
    {
        var version = ++_printerVersion;
        PrinterProgress.IsActive = true;
        SetFeaturesEnabled(false);
        PrinterPreferencesButton.IsEnabled = false;
        UpdatePrimaryEnabled();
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
            _saved = _saved with { LastPrinter = printer };
            _printStore.Save(_saved);
        }
        catch (Exception ex)
        {
            if (version != _printerVersion) return;
            ShowPrinterError(ex.Message);
        }

        // On failure the previous ticket (if any) stays in force and the controls show it again.
        RebuildFeatureControls();
        PrinterProgress.IsActive = false;
        PrinterPreferencesButton.IsEnabled = _ticket is not null;
        // A started sync runs this tail again once it finishes.
        if (syncFlow && SyncFlowSelections()) return;
        UpdateAutomaticAvailability();
        UpdatePresetPanel();
        UpdateFlowWarning();
        UpdatePrimaryEnabled();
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
        DetachPreset();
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
            DetachPreset();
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

    /// <summary>
    /// Applies the driver settings of the current print flow on top of the ticket. Returns true when a
    /// driver update was started.
    /// </summary>
    private bool SyncFlowSelections()
    {
        if (!IsPrintSelected || _ticket is null || _printerName is null) return false;

        var current = PrintTicketXml.ReadSelections(_ticket);
        var delta = PrintTicketXml.FlowSelections(CurrentFlow, _capabilities)
            .Where(w => !current.TryGetValue(w.Key, out var now) || now != w.Value)
            .ToDictionary(w => w.Key, w => w.Value);
        if (delta.Count == 0)
        {
            UpdateFlowWarning();
            return false;
        }

        var printer = _printerName;
        var baseTicket = _ticket;
        FlowWarning.IsOpen = false;
        _ = UpdateTicketAsync(printer, () =>
            PrinterDriver.MergeAndValidate(printer, baseTicket, PrintTicketXml.BuildDelta(delta)));
        return true;
    }

    private void UpdateAutomaticAvailability()
    {
        if (_ticket is null) return;
        var supported = PrintTicketXml.SupportsAutomaticTwoSided(_capabilities);
        AutomaticFlow.IsEnabled = supported;
        if (!supported && FlowBox.SelectedIndex == 1) FlowBox.SelectedIndex = 2;
    }

    /// <summary>The driver can drop duplex when another setting (paper type, source) conflicts with it.</summary>
    private void UpdateFlowWarning()
    {
        var lost = IsPrintSelected
            && CurrentFlow == PrintFlow.AutomaticTwoSided
            && _ticket is not null
            && !(PrintTicketXml.ReadSelections(_ticket).TryGetValue(PrintTicketXml.Duplex, out var duplex)
                 && duplex == PrintTicketXml.TwoSidedLongEdge);
        FlowWarning.Message = "The printer driver turned automatic two-sided printing off for the current settings. "
            + "Choose Manual two-sided, or change the paper settings under Advanced settings.";
        FlowWarning.IsOpen = lost;
        UpdatePrimaryEnabled();
    }

    private void UpdatePresetPanel()
    {
        var show = _printerName is not null && PrintTicketXml.SupportsColor(_capabilities);
        PresetPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var names = _saved.Presets.TryGetValue(_printerName!, out var presets)
            ? presets.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        var selected = _presetName is null ? -1 : names.FindIndex(n => string.Equals(n, _presetName, StringComparison.OrdinalIgnoreCase));
        if (selected < 0) _presetName = null;
        Quietly(() =>
        {
            PresetBox.ItemsSource = new[] { CurrentDriverSettings }.Concat(names).ToList();
            PresetBox.SelectedIndex = selected + 1;
        });
        DeletePresetButton.IsEnabled = selected >= 0;
    }

    /// <summary>A hand edit of the driver settings means the selected preset no longer describes them.</summary>
    private void DetachPreset()
    {
        if (_presetName is null || _printerName is null) return;
        _presetName = null;
        _saved.LastPresets.Remove(_printerName);
        _printStore.Save(_saved);
        Quietly(() => PresetBox.SelectedIndex = 0);
        DeletePresetButton.IsEnabled = false;
    }

    private async void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingControls || _printerName is null || _ticket is null || PresetBox.SelectedIndex < 0) return;
        var printer = _printerName;

        if (PresetBox.SelectedIndex == 0)
        {
            _presetName = null;
            _saved.LastPresets.Remove(printer);
            _printStore.Save(_saved);
            DeletePresetButton.IsEnabled = false;
            return;
        }

        var name = (string)PresetBox.SelectedItem;
        if (!_saved.Presets.TryGetValue(printer, out var presets) || !presets.TryGetValue(name, out var presetTicket)) return;
        _presetName = name;
        // syncFlow re-applies the flow's duplex, paper and source on top of the preset.
        await UpdateTicketAsync(printer, () => ValidateOrDefault(printer, presetTicket), syncFlow: true);
        _saved.LastPresets[printer] = name;
        _printStore.Save(_saved);
    }

    private void OnPresetNameChanged(object sender, TextChangedEventArgs e) =>
        ConfirmSavePresetButton.IsEnabled = PresetNameBox.Text.Trim().Length > 0;

    private void OnSavePreset(object sender, RoutedEventArgs e)
    {
        if (_printerName is not { } printer || _ticket is null) return;
        var name = PresetNameBox.Text.Trim();
        if (name.Length == 0) return;

        if (!_saved.Presets.TryGetValue(printer, out var presets))
            _saved.Presets[printer] = presets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        presets[name] = _ticket;
        _presetName = name;
        _saved.LastPresets[printer] = name;
        _printStore.Save(_saved);
        UpdatePresetPanel();
        SavePresetButton.Flyout.Hide();
        PresetNameBox.Text = "";
    }

    private void OnDeleteFlyoutOpening(object sender, object e) =>
        DeletePresetText.Text = $"Delete the preset \"{_presetName}\"?";

    private void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if (_printerName is not { } printer || _presetName is null) return;
        if (_saved.Presets.TryGetValue(printer, out var presets)) presets.Remove(_presetName);
        _saved.LastPresets.Remove(printer);
        _presetName = null;
        _printStore.Save(_saved);
        UpdatePresetPanel();
        DeletePresetButton.Flyout.Hide();
    }

    private void UpdateBackControls()
    {
        UpdateBackControls((PdfBackPlacement)Math.Max(0, PdfBacksBox.SelectedIndex),
            PdfBackLayoutBox, PdfUpsideDownBox, PdfReverseBackOrderBox);
        UpdateBackControls(SheetOptions().WithFlow(CurrentFlow).Backs,
            PrintBackLayoutBox, PrintUpsideDownBox, PrintReverseBackOrderBox);

        static void UpdateBackControls(PdfBackPlacement placement, ComboBox layout, CheckBox upsideDown, CheckBox reverse)
        {
            var hasBacks = placement != PdfBackPlacement.None ? Visibility.Visible : Visibility.Collapsed;
            layout.Visibility = hasBacks;
            upsideDown.Visibility = hasBacks;
            reverse.Visibility = placement == PdfBackPlacement.AtEnd ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateSettingsPanels()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        NormalSheetPanel.Visibility = silhouette ? Visibility.Collapsed : Visibility.Visible;
        SilhouetteSheetPanel.Visibility = silhouette ? Visibility.Visible : Visibility.Collapsed;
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

    /// <summary>The sheet fields shared by both outputs; back settings are added per output.</summary>
    private PrintPdfOptions SheetOptions()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        return new PrintPdfOptions(
            silhouette ? PdfExportType.Silhouette : PdfExportType.Normal,
            (silhouette ? SilhouettePaperBox.SelectedIndex : NormalPaperBox.SelectedIndex) == 1
                ? SilhouettePaperSize.Letter
                : SilhouettePaperSize.A4,
            RegistrationBox.SelectedIndex == 1
                ? SilhouetteRegistrationMarks.Four
                : SilhouetteRegistrationMarks.Three);
    }

    private PrintPdfOptions BuildOptions() => IsPrintSelected
        ? SheetOptions().WithFlow(CurrentFlow) with
        {
            BackLayout = (PdfBackLayout)Math.Max(0, PrintBackLayoutBox.SelectedIndex),
            BacksUpsideDown = PrintUpsideDownBox.IsChecked == true,
            ReverseBackOrder = PrintReverseBackOrderBox.IsChecked == true,
        }
        : SheetOptions() with
        {
            Backs = (PdfBackPlacement)Math.Max(0, PdfBacksBox.SelectedIndex),
            BackLayout = (PdfBackLayout)Math.Max(0, PdfBackLayoutBox.SelectedIndex),
            BacksUpsideDown = PdfUpsideDownBox.IsChecked == true,
            ReverseBackOrder = PdfReverseBackOrderBox.IsChecked == true,
        };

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
