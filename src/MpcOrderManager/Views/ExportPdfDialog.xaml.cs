using System.Globalization;
using System.Xml.Linq;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Printing;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>Card sheet settings, page selection, and either PDF or printer output.</summary>
public sealed partial class ExportPdfDialog : ContentDialog
{
    private const string CurrentSettingsLabel = "Current driver settings";
    private static readonly EpsonColorMode[] DriverColorModes = [EpsonColorMode.Vivid, EpsonColorMode.Standard, EpsonColorMode.AdobeRgb];

    private readonly MpcOrder _order;
    private readonly IAutofillImageSource _imageSource;
    private bool _isLoaded;
    private (int Layout, int Orientation) _pdfBackGeometry;
    private (int Layout, int Orientation) _printBackGeometry;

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
    private byte[]? _devMode;
    private bool _epson;
    private ColorCorrectionMode _colorMode;
    // Debounces driver round-trips while a color slider is being dragged.
    private readonly DispatcherQueueTimer _driverColorTimer;
    private readonly List<(SettingsExpander Section, SettingsCard Card)> _featureCards = [];

    public ExportPdfDialog(MpcOrder order, IAutofillImageSource imageSource, nint ownerHwnd)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(imageSource);
        _order = order;
        _imageSource = imageSource;
        _ownerHwnd = ownerHwnd;
        InitializeComponent();
        _driverColorTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _driverColorTimer.Interval = TimeSpan.FromMilliseconds(400);
        _driverColorTimer.IsRepeating = false;
        _driverColorTimer.Tick += (_, _) => ApplyColorToDriver();
        Loaded += OnLoaded;
    }

    public PrintPdfOptions Options => BuildOptions();

    /// <summary>True when the primary button prints instead of saving a PDF.</summary>
    public bool IsPrintSelected => OutputBar.SelectedItem == PrintOutputItem;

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
        // ContentDialog does not stretch its content; size it from the window.
        RootGrid.Width = Math.Clamp(XamlRoot.Size.Width - 120, 900, 1240);
        RootGrid.Height = Math.Clamp(XamlRoot.Size.Height - 220, 560, 860);
        _isLoaded = true;
        _saved = _printStore.Load();
        Quietly(() =>
        {
            if (_saved.PrintSelected) OutputBar.SelectedItem = PrintOutputItem;
            FlowBox.SelectedIndex = (int)_saved.LastFlow;
        });
        ApplyFlowDefaults();
        UpdateOutputPanels();
        UpdateSettingsPanels();
        UpdateBackControls();
        UpdateFlowDescription();
        if (IsPrintSelected) PrinterExpander.IsExpanded = true;
        QueuePreview();
        _ = LoadPrintersAsync();
        // After the first layout, so the sections do not fly in from the corner.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, AnimateLayoutShifts);
    }

    /// <summary>
    /// The expander animates only its content; the layout below it jumps. Sliding every stacked element
    /// to its new offset makes opening and closing sections (and the accordion) move smoothly.
    /// </summary>
    private void AnimateLayoutShifts()
    {
        FrameworkElement[] stacked =
        [
            SheetExpander, BackLayoutExpander, PdfPanel, PrintPanel, BacksExpander, PrintingNote,
            PrinterError, FlowWarning, PrinterExpander, PrintSetupExpander, ColorExpander, AdvancedExpander,
        ];
        foreach (var element in stacked)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var slide = visual.Compositor.CreateVector3KeyFrameAnimation();
            slide.Target = "Offset";
            slide.Duration = TimeSpan.FromMilliseconds(250);
            slide.InsertExpressionKeyFrame(1f, "this.FinalValue");
            var animations = visual.Compositor.CreateImplicitAnimationCollection();
            animations["Offset"] = slide;
            visual.ImplicitAnimations = animations;
        }
    }

    private void OnOutputChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_isLoaded || _updatingControls) return;
        _saved = _saved with { PrintSelected = IsPrintSelected };
        _printStore.Save(_saved);
        UpdateOutputPanels();
        UpdateBackControls();
        if (IsPrintSelected) PrinterExpander.IsExpanded = true;
        else BacksExpander.IsExpanded = true;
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
        IsPrimaryButtonEnabled = _selectionValid &&
            (!IsPrintSelected || (_ticket is not null && !PrinterProgress.IsActive && !FlowWarning.IsOpen));

    private void OnExportTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded) return;
        // Silhouette backs print upside-down by default; normal ones do not.
        _pdfBackGeometry.Orientation = ExportTypeBox.SelectedIndex == 1 ? 1 : 0;
        ApplyFlowDefaults();
        UpdateSettingsPanels();
        UpdateBackControls();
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
        _printBackGeometry = ((int)options.BackLayout, options.BacksUpsideDown ? 1 : 0);
        Quietly(() => PrintBackOrderBox.SelectedIndex = options.ReverseBackOrder ? 1 : 0);
    }

    private void UpdateFlowDescription() =>
        FlowCard.Description = CurrentFlow switch
        {
            PrintFlow.FrontsOnly =>
                "Prints the fronts only. Use it for cards without custom backs, or when you print the backs another way.",
            PrintFlow.AutomaticTwoSided =>
                "The printer turns each sheet over by itself. Use it when your paper goes through the printer's duplexer, usually plain paper of normal weight. Plain paper and the lower cassette are selected for you when the printer has them; on an Epson ET-8500 that is the only combination that prints two-sided automatically.",
            _ =>
                "Prints the selected fronts, then pauses for you to re-feed the sheets for the selected backs. Use it for card stock, photo or glossy paper, or the rear feed slot.",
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
        _devMode = null;
        _epson = false;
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
            var (ticket, capabilities, devMode) = await Task.Run(() =>
            {
                var produced = produceTicket();
                return (produced, PrintTicketXml.ParseCapabilities(PrinterDriver.GetCapabilities(printer, produced)),
                    PrinterDriver.ToDevMode(printer, produced));
            });
            if (version != _printerVersion) return;

            _printerName = printer;
            _ticket = ticket;
            _capabilities = capabilities;
            _devMode = devMode;
            _epson = EpsonColorControls.IsSupported(devMode);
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
        UpdateColorPanel();
        UpdateFlowWarning();
        UpdateSummaries();
        UpdatePrimaryEnabled();
    }

    private void ShowPrinterError(string message)
    {
        PrinterError.Message = message;
        PrinterError.IsOpen = true;
    }

    private void RebuildFeatureControls()
    {
        foreach (var (section, card) in _featureCards) section.Items.Remove(card);
        _featureCards.Clear();
        var reverse = _ticket is null ? null : PrintTicketXml.ReversePageOrderFeature(_capabilities);
        var selections = _ticket is null ? null : PrintTicketXml.ReadSelections(_ticket);
        Quietly(() =>
        {
            ReverseDriverBox.Tag = reverse;
            ReverseDriverBox.ItemsSource = reverse?.Options.Select((option, i) =>
                $"{(i == 0 ? "Off" : "On")} — {option.DisplayName}").ToArray();
            ReverseDriverBox.SelectedIndex = reverse is not null && selections!.TryGetValue(reverse.Name, out var order)
                ? reverse.Options.ToList().FindIndex(option => option.Name == order)
                : -1;
            ReverseDriverBox.PlaceholderText = reverse is null ? "Unavailable from driver" : "Driver default";
            ReverseDriverBox.IsEnabled = reverse is not null;
        });
        if (selections is null)
        {
            PrintSetupExpander.Visibility = Visibility.Collapsed;
            return;
        }

        var features = PrintTicketXml.UserEditable(_capabilities)
            .Select(feature => (Feature: feature, Order: PrintTicketXml.PrintSetupOrder(feature.Name)))
            .OrderBy(item => item.Order);
        foreach (var (feature, order) in features)
        {
            if (feature.Name == reverse?.Name) continue;
            var selected = selections.TryGetValue(feature.Name, out var option)
                ? feature.Options.ToList().FindIndex(o => o.Name == option)
                : -1;
            var combo = new ComboBox
            {
                ItemsSource = feature.Options.Select(o => o.DisplayName).ToList(),
                SelectedIndex = selected,
                MinWidth = 200,
                Tag = feature,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(combo, feature.DisplayName);
            // Attached after the initial selection so building the controls never counts as a user change.
            combo.SelectionChanged += OnFeatureChanged;
            var card = new SettingsCard { Header = feature.DisplayName, Content = combo };
            var section = order < 0 ? AdvancedExpander : PrintSetupExpander;
            if (order < 0) section.Items.Insert(section.Items.IndexOf(PrinterPreferencesCard), card);
            else section.Items.Add(card);
            _featureCards.Add((section, card));
        }
        PrintSetupExpander.Visibility = PrintSetupExpander.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnFeatureChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (_updatingControls || combo.SelectedIndex < 0 || _ticket is null || combo.Tag is not PrinterFeature feature) return;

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
        foreach (var (_, card) in _featureCards) ((ComboBox)card.Content).IsEnabled = enabled;
        ReverseDriverBox.IsEnabled = enabled && ReverseDriverBox.Tag is PrinterFeature;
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

    private void UpdatePresetList()
    {
        if (_printerName is null) return;

        var names = _saved.Presets.TryGetValue(_printerName!, out var presets)
            ? presets.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        var selected = _presetName is null ? -1 : names.FindIndex(n => string.Equals(n, _presetName, StringComparison.OrdinalIgnoreCase));
        if (selected < 0) _presetName = null;
        Quietly(() =>
        {
            PresetBox.ItemsSource = new[] { CurrentSettingsLabel }.Concat(names).ToList();
            PresetBox.SelectedIndex = selected + 1;
        });
        DeletePresetButton.IsEnabled = selected >= 0;
        UpdateSummaries();
    }

    // Load and Empty always set it.
    private Dictionary<string, SavedColorState> ColorStates => _saved.ColorStates!;

    private ColorCorrectionMode ModeAt(int index) => _epson
        ? (ColorCorrectionMode)Math.Max(0, index)
        : index == 1 ? ColorCorrectionMode.InApp : ColorCorrectionMode.PrinterDefault;

    private int IndexOf(ColorCorrectionMode mode) => _epson
        ? (int)mode
        : mode == ColorCorrectionMode.InApp ? 1 : 0;

    private static int Value(Slider slider) => (int)Math.Round(slider.Value);

    private ColorAdjustment CurrentInApp() => new(
        Value(InAppBrightness), Value(InAppContrast), Value(InAppSaturation), InAppGamma.Value / 100,
        Value(InAppCyan), Value(InAppMagenta), Value(InAppYellow));

    private EpsonColorSettings CurrentDriverSettings() => new(
        DriverColorModes[Math.Max(0, DriverColorModeBox.SelectedIndex)],
        Value(DriverBrightness), Value(DriverContrast), Value(DriverSaturation),
        Value(DriverCyan), Value(DriverMagenta), Value(DriverYellow));

    /// <summary>Shows the color correction mode the printer is in, with its values, and the preset list.</summary>
    private void UpdateColorPanel()
    {
        var printer = _printerName;
        var visible = printer is not null && _ticket is not null;
        ColorExpander.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;

        var state = ColorStates.GetValueOrDefault(printer!);
        var epsonMode = _epson ? EpsonColorControls.ReadMode(_devMode!) : null;
        // An Epson DEVMODE is the truth; for other printers the app remembers the mode itself.
        _colorMode = _epson
            ? epsonMode ?? ColorCorrectionMode.PrinterDefault
            : state?.Mode == ColorCorrectionMode.InApp ? ColorCorrectionMode.InApp : ColorCorrectionMode.PrinterDefault;
        ColorModeCard.Description = _epson && epsonMode is null
            ? "Printer preferences currently use PhotoEnhance or ICM. Choose a mode here to replace it."
            : "Only one system corrects colors at a time.";

        Quietly(() =>
        {
            ColorModeBox.ItemsSource = _epson
                ? new[] { "Printer default", "Printer driver", "In app" }
                : new[] { "Printer default", "In app" };
            ColorModeBox.SelectedIndex = IndexOf(_colorMode);

            // While a slider is still being dragged the driver values are older than the sliders.
            if (_epson && !_driverColorTimer.IsRunning)
            {
                var driver = EpsonColorControls.Read(_devMode!);
                DriverColorModeBox.SelectedIndex = Array.IndexOf(DriverColorModes, driver.ColorMode);
                DriverBrightness.Value = driver.Brightness;
                DriverContrast.Value = driver.Contrast;
                DriverSaturation.Value = driver.Saturation;
                DriverCyan.Value = driver.Cyan;
                DriverMagenta.Value = driver.Magenta;
                DriverYellow.Value = driver.Yellow;
            }

            var inApp = state?.InApp ?? ColorAdjustment.None;
            InAppBrightness.Value = inApp.Brightness;
            InAppContrast.Value = inApp.Contrast;
            InAppSaturation.Value = inApp.Saturation;
            InAppGamma.Value = Math.Round(inApp.Gamma * 100);
            InAppCyan.Value = inApp.Cyan;
            InAppMagenta.Value = inApp.Magenta;
            InAppYellow.Value = inApp.Yellow;
        });

        UpdateColorSections();
        UpdatePresetList();
        QueuePreview();
    }

    private void UpdateColorSections()
    {
        var driver = _colorMode == ColorCorrectionMode.Driver ? Visibility.Visible : Visibility.Collapsed;
        DriverColorModeCard.Visibility = driver;
        DriverSlidersCard.Visibility = driver;
        InAppSlidersCard.Visibility = _colorMode == ColorCorrectionMode.InApp ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnColorModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _updatingControls || _printerName is not { } printer || ColorModeBox.SelectedIndex < 0) return;
        _colorMode = ModeAt(ColorModeBox.SelectedIndex);
        DetachPreset();
        ColorStates[printer] = new SavedColorState(_colorMode, CurrentInApp());
        _printStore.Save(_saved);
        UpdateColorSections();
        QueuePreview();
        if (_epson) ApplyColorToDriver();
    }

    /// <summary>Writes the chosen color correction mode into the printer's driver settings (Epson only).</summary>
    private void ApplyColorToDriver()
    {
        if (!_epson || _ticket is null || _printerName is null) return;
        var printer = _printerName;
        var baseTicket = _ticket;
        var mode = _colorMode;
        var settings = CurrentDriverSettings();
        _ = UpdateTicketAsync(printer, () =>
        {
            var devMode = PrinterDriver.ToDevMode(printer, baseTicket);
            switch (mode)
            {
                case ColorCorrectionMode.Driver: EpsonColorControls.WriteDriver(devMode, settings); break;
                case ColorCorrectionMode.InApp: EpsonColorControls.WriteNoAdjustment(devMode); break;
                default: EpsonColorControls.WritePrinterDefault(devMode); break;
            }

            return ValidateOrDefault(printer, PrinterDriver.FromDevMode(printer, devMode));
        });
    }

    private void OnDriverColorChanged(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _updatingControls) return;
        DriverColorEdited();
    }

    private void DriverColorEdited()
    {
        DetachPreset();
        QueuePreview();
        _driverColorTimer.Stop();
        _driverColorTimer.Start();
    }

    private void OnInAppColorChanged(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _updatingControls) return;
        InAppColorEdited();
    }

    private void InAppColorEdited()
    {
        DetachPreset();
        if (_printerName is { } printer) ColorStates[printer] = new SavedColorState(_colorMode, CurrentInApp());
        QueuePreview();
    }

    private void OnResetDriverColor(object sender, RoutedEventArgs e)
    {
        Quietly(() =>
        {
            DriverColorModeBox.SelectedIndex = 0;
            DriverBrightness.Value = DriverContrast.Value = DriverSaturation.Value = 0;
            DriverCyan.Value = DriverMagenta.Value = DriverYellow.Value = 0;
        });
        DriverColorEdited();
    }

    private void OnResetInAppColor(object sender, RoutedEventArgs e)
    {
        Quietly(() =>
        {
            InAppBrightness.Value = InAppContrast.Value = InAppSaturation.Value = 0;
            InAppGamma.Value = 100;
            InAppCyan.Value = InAppMagenta.Value = InAppYellow.Value = 0;
        });
        InAppColorEdited();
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
        UpdateSummaries();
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
            UpdateSummaries();
            return;
        }

        var name = (string)PresetBox.SelectedItem;
        if (!_saved.Presets.TryGetValue(printer, out var presets) || !presets.TryGetValue(name, out var preset)) return;
        _presetName = name;
        // For printers without a driver map the mode comes from here; an Epson DEVMODE carries its own.
        ColorStates[printer] = new SavedColorState(preset.Mode, preset.InApp);
        // syncFlow re-applies the flow's duplex, paper and source on top of the preset.
        await UpdateTicketAsync(printer, () => ValidateOrDefault(printer, preset.Ticket), syncFlow: true);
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
            _saved.Presets[printer] = presets = new Dictionary<string, SavedColorPreset>(StringComparer.OrdinalIgnoreCase);
        presets[name] = new SavedColorPreset(_ticket, _colorMode, CurrentInApp());
        _presetName = name;
        _saved.LastPresets[printer] = name;
        _printStore.Save(_saved);
        UpdatePresetList();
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
        UpdatePresetList();
        DeletePresetButton.Flyout.Hide();
    }

    private void UpdateBackControls()
    {
        var options = BuildOptions();
        BackLayoutExpander.Visibility = options.IncludeBacks ? Visibility.Visible : Visibility.Collapsed;
        PdfBackOrderCard.Visibility = PdfBacksBox.SelectedIndex == (int)PdfBackPlacement.AtEnd
            ? Visibility.Visible : Visibility.Collapsed;
        PrintBackOrderCard.Visibility = IsPrintSelected && CurrentFlow == PrintFlow.ManualTwoSided
            ? Visibility.Visible : Visibility.Collapsed;
        if (!options.IncludeBacks) return;

        var geometry = IsPrintSelected ? _printBackGeometry : _pdfBackGeometry;
        Quietly(() =>
        {
            BackLayoutBox.SelectedIndex = geometry.Layout;
            BackOrientationBox.SelectedIndex = geometry.Orientation;
        });

        var layout = PdfExporter.GetLayout(options);
        FrontDiagram.Content = BackDiagram("Front reference", layout, options.Type);
        MirrorPositionsOption.Content = BackDiagram("Positions only", layout, options.Type, mirror: true);
        LinearOption.Content = BackDiagram("Same positions", layout, options.Type);
        MirroredOption.Content = BackDiagram("Mirrored", layout, options.Type, mirror: true, mirrorArt: true);
        UprightOption.Content = BackDiagram("Upright", layout, options.Type, singleCard: true);
        RotatedOption.Content = BackDiagram("Rotated 180°", layout, options.Type, rotate: true, singleCard: true);
        BackLayoutHint.Text = options.Type == PdfExportType.Silhouette
            ? "Positions only swaps rows. Mirrored also flips each image top to bottom."
            : "Positions only swaps columns. Mirrored also flips each image left to right.";
    }

    private void OnBackGeometryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _updatingControls || BackLayoutBox.SelectedIndex < 0 || BackOrientationBox.SelectedIndex < 0) return;
        var geometry = (BackLayoutBox.SelectedIndex, BackOrientationBox.SelectedIndex);
        if (IsPrintSelected) _printBackGeometry = geometry;
        else _pdfBackGeometry = geometry;
        QueuePreview(focusBack: true);
    }

    private StackPanel BackDiagram(string caption, SilhouetteLayout layout, PdfExportType type,
        bool mirror = false, bool rotate = false, bool singleCard = false, bool mirrorArt = false)
    {
        var drawing = new StackPanel { Spacing = 2 };
        drawing.Children.Add(new TextBlock { Text = caption });
        var cells = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        for (var column = 0; column < (singleCard ? 1 : layout.Columns); column++)
            cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        for (var row = 0; row < (singleCard ? 1 : layout.Rows); row++)
            cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });

        for (var index = 0; index < (singleCard ? 1 : layout.CardsPerSheet); index++)
        {
            var (column, row) = PdfExporter.GetCardCell(index, layout, type, mirror);
            var marker = mirrorArt ? type == PdfExportType.Silhouette ? "↙" : "↗" : "↖";
            var art = new TextBlock
            {
                Text = singleCard ? "↑" : index == 0 ? $"1{marker}" : (index + 1).ToString(CultureInfo.InvariantCulture),
                FontSize = singleCard ? 17 : 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (rotate)
            {
                art.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                art.RenderTransform = new RotateTransform { Angle = 180 };
            }
            var cell = new Border { Style = (Style)Resources["BackDiagramCellStyle"], Child = art };
            Grid.SetColumn(cell, column);
            Grid.SetRow(cell, row);
            cells.Children.Add(cell);
        }

        drawing.Children.Add(new TextBlock { Text = "Top edge", FontSize = 12 });
        drawing.Children.Add(cells);
        return drawing;
    }

    private void UpdateSettingsPanels()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        NormalPaperCard.Visibility = silhouette ? Visibility.Collapsed : Visibility.Visible;
        var silhouetteOnly = silhouette ? Visibility.Visible : Visibility.Collapsed;
        SilhouettePaperCard.Visibility = silhouetteOnly;
        RegistrationCard.Visibility = silhouetteOnly;
        TestSheetCard.Visibility = silhouetteOnly;
        TemplatesCard.Visibility = silhouetteOnly;
    }

    // Instance, not static: x:Bind emits an instance call.
    private string SliderText(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture);

    // Accordion: opening a section closes the others.
    private void OnSectionExpanded(object? sender, EventArgs e)
    {
        // The parser raises Expanded for IsExpanded="True" while later sections do not exist yet.
        if (!_isLoaded) return;
        foreach (var section in new[] { SheetExpander, BackLayoutExpander, BacksExpander, PrinterExpander, PrintSetupExpander, ColorExpander, AdvancedExpander })
            if (!ReferenceEquals(section, sender)) section.IsExpanded = false;
    }

    /// <summary>One-line digest of each section's current choices, shown on its header.</summary>
    private void UpdateSummaries()
    {
        var sheet = SheetOptions();
        var silhouette = sheet.Type == PdfExportType.Silhouette;
        SheetSummary.Text = $"{(silhouette ? "Silhouette" : "Normal")} · {(sheet.PaperSize == SilhouettePaperSize.Letter ? "US Letter" : "A4")}"
            + (silhouette && RegistrationBox.SelectedIndex == 1 ? " · 4 marks" : "")
            + (sheet.TestSheet ? " · cut test" : "");

        var backs = (PdfBackPlacement)Math.Max(0, PdfBacksBox.SelectedIndex);
        BacksSummary.Text = backs == PdfBackPlacement.None
            ? "No backs"
            : backs == PdfBackPlacement.Alternated ? "Alternated" : "At the end";
        var geometry = IsPrintSelected ? _printBackGeometry : _pdfBackGeometry;
        var backLayout = (PdfBackLayout)geometry.Layout switch
        {
            PdfBackLayout.Mirrored => "Mirrored",
            PdfBackLayout.Linear => "Same positions",
            _ => "Positions only",
        };
        BackLayoutSummary.Text = $"{backLayout} · {(geometry.Orientation == 1 ? "Rotated 180°" : "Upright")}";

        var flow = CurrentFlow switch
        {
            PrintFlow.FrontsOnly => "Fronts only",
            PrintFlow.AutomaticTwoSided => "Automatic two-sided",
            _ => "Manual two-sided",
        };
        PrinterSummary.Text = $"{_printerName ?? "No printer"} · {flow}";

        ColorSummary.Text = _colorMode switch
        {
            ColorCorrectionMode.PrinterDefault => "Printer default",
            ColorCorrectionMode.Driver => "Printer driver",
            _ => "In app",
        } + (_presetName is null ? "" : $" · {_presetName}");

        PrintSetupSummary.Text = string.Join(" · ", PrintSetupExpander.Items.OfType<SettingsCard>().Take(2)
            .Select(card => ((ComboBox)card.Content).SelectedItem).OfType<string>());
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
                : SilhouetteRegistrationMarks.Three,
            TestSheet: silhouette && TestSheetSwitch.IsOn);
    }

    private PrintPdfOptions BuildOptions() => IsPrintSelected
        ? SheetOptions().WithFlow(CurrentFlow) with
        {
            BackLayout = (PdfBackLayout)_printBackGeometry.Layout,
            BacksUpsideDown = _printBackGeometry.Orientation == 1,
            ReverseBackOrder = PrintBackOrderBox.SelectedIndex == 1,
            Color = _colorMode == ColorCorrectionMode.InApp ? CurrentInApp() : null,
        }
        : SheetOptions() with
        {
            Backs = (PdfBackPlacement)Math.Max(0, PdfBacksBox.SelectedIndex),
            BackLayout = (PdfBackLayout)_pdfBackGeometry.Layout,
            BacksUpsideDown = _pdfBackGeometry.Orientation == 1,
            ReverseBackOrder = PdfBackOrderBox.SelectedIndex == 1,
        };

    /// <summary>The export options, except that Epson driver color is approximated in-app since the driver cannot render a preview.</summary>
    private PrintPdfOptions PreviewOptions() => IsPrintSelected && _colorMode == ColorCorrectionMode.Driver
        ? BuildOptions() with { Color = ColorAdjustment.ApproximateEpson(CurrentDriverSettings()) }
        : BuildOptions();

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        if (_isLoaded) _printStore.Save(_saved);
        _driverColorTimer.Stop();
        _isLoaded = false;
        _printerVersion++;
        CancelPreview();
    }
}
