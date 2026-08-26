using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.Autofill;
using MpcOrderManager.Models;

namespace MpcOrderManager.Views;

public sealed partial class AutofillSetupDialog : ContentDialog
{
    private const int LastStep = 3;
    private readonly MpcOrder _order;
    private readonly int _uniqueImageCount;
    private int _step;

    public AutofillSetupDialog(MpcOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        InitializeComponent();

        _order = order;
        _uniqueImageCount = AutofillPreflight.BuildImageRequests(order).Count;
        if (order.Quantity > 612)
        {
            SplitPanel.Visibility = Visibility.Visible;
            SplitHeading.Text = $"This {order.Quantity}-card order needs more than one project";
        }

        FulfilmentButtons.SelectionChanged += OnFulfilmentChanged;
        UpdateStep();
    }

    public AutofillOptions? Options { get; private set; }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!ValidateCurrentStep())
        {
            args.Cancel = true;
            return;
        }

        if (_step < LastStep)
        {
            args.Cancel = true;
            _step++;
            UpdateStep();
            return;
        }

        Options = BuildOptions();
    }

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_step == 0) return;
        _step--;
        UpdateStep();
    }

    private void UpdateStep()
    {
        DestinationPanel.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProjectPanel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        ImagesPanel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        ReviewPanel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        DestinationStepBar.Value = _step >= 0 ? 1 : 0;
        ProjectStepBar.Value = _step >= 1 ? 1 : 0;
        ImagesStepBar.Value = _step >= 2 ? 1 : 0;
        ReviewStepBar.Value = _step >= 3 ? 1 : 0;
        IsSecondaryButtonEnabled = _step > 0;
        PrimaryButtonText = _step == LastStep ? "Start Autofill" : "Next";
        ValidationInfo.IsOpen = false;

        StepHeading.Text = _step switch
        {
            0 => "Choose where to Autofill",
            1 => "Choose the project flow",
            2 => "Prepare images for upload",
            _ => "Review and start",
        };

        if (_step == LastStep) UpdateReview();
    }

    private bool ValidateCurrentStep()
    {
        string? error = _step switch
        {
            0 when SiteBox.SelectedItem is null || BrowserBox.SelectedItem is null =>
                "Choose both a printing site and a browser.",
            0 when NullIfWhiteSpace(BrowserPathBox.Text) is { } browserPath && !File.Exists(browserPath) =>
                "The custom browser executable could not be found.",
            1 when string.IsNullOrWhiteSpace(ProjectNameBox.Text) =>
                "Enter a name for saved project checkpoints.",
            1 when AutoSaveSwitch.IsOn && !IsWholeNumberInRange(AutoSaveThresholdBox.Value, 1, int.MaxValue) =>
                "The save interval must be a whole number of at least 1.",
            1 when !TryParseProjectSizes(out _) =>
                $"Project sizes must be whole numbers from 1 to 612 and add up to {_order.Quantity}.",
            2 when PostProcessingSwitch.IsOn && !IsWholeNumberInRange(MaxDpiBox.Value, 100, 1200) =>
                "Maximum DPI must be a whole number from 100 to 1200.",
            _ => null,
        };

        ValidationInfo.Message = error ?? string.Empty;
        ValidationInfo.IsOpen = error is not null;
        return error is null;
    }

    private AutofillOptions BuildOptions()
    {
        _ = TryParseProjectSizes(out var projectSizes);
        var processing = PostProcessingSwitch.IsOn
            ? new ImagePostProcessingOptions(true, (int)MaxDpiBox.Value)
            : null;

        return new AutofillOptions(
            TargetSite: SelectedEnum<AutofillTargetSite>(SiteBox),
            Browser: SelectedEnum<AutofillBrowser>(BrowserBox),
            Fulfilment: SelectedEnum<AutofillFulfilment>(FulfilmentButtons),
            BrowserBinaryPath: NullIfWhiteSpace(BrowserPathBox.Text),
            ProjectName: ProjectNameBox.Text.Trim(),
            AutoSaveThreshold: AutoSaveSwitch.IsOn ? (int)AutoSaveThresholdBox.Value : null,
            PreventSleep: PreventSleepBox.IsChecked == true,
            ImagePostProcessing: processing,
            ProjectSizes: projectSizes);
    }

    private void UpdateReview()
    {
        var site = ((ComboBoxItem)SiteBox.SelectedItem).Content?.ToString();
        var browser = ((ComboBoxItem)BrowserBox.SelectedItem).Content?.ToString();
        var fulfilment = SelectedEnum<AutofillFulfilment>(FulfilmentButtons);
        var needsAccount = AutoSaveSwitch.IsOn || fulfilment != AutofillFulfilment.NewProject;
        _ = TryParseProjectSizes(out var sizes);
        var projectCount = sizes?.Count ?? (int)Math.Ceiling(_order.Quantity / 612d);

        ReviewOrderText.Text = $"{_order.Quantity} cards · {_uniqueImageCount} unique front/back images";
        ReviewDestinationText.Text = $"{site} in {browser}";
        ReviewProjectText.Text = fulfilment switch
        {
            AutofillFulfilment.AppendToProject => "Add cards after the selected saved project",
            AutofillFulfilment.ContinueProject => "Update the selected saved project to match this order",
            _ => "Create a new project",
        };
        ReviewAccountText.Text = !needsAccount
            ? "Anonymous run; no automatic checkpoints"
            : AutoSaveSwitch.IsOn
                ? $"Sign-in required; save every {(int)AutoSaveThresholdBox.Value} unique images"
                : "Sign-in required; no automatic checkpoints";
        ReviewImagesText.Text = PostProcessingSwitch.IsOn
            ? $"Reduce images above {(int)MaxDpiBox.Value} DPI; keep computer awake: {YesNo(PreventSleepBox.IsChecked == true)}"
            : $"Keep original image sizes; keep computer awake: {YesNo(PreventSleepBox.IsChecked == true)}";
        ReviewSplitText.Text = projectCount == 1
            ? "1 project"
            : $"{projectCount} projects: {(sizes is null ? "automatic 612-card splits" : string.Join(", ", sizes))}";
    }

    private void OnFulfilmentChanged(object sender, SelectionChangedEventArgs e)
    {
        var existing = SelectedEnum<AutofillFulfilment>(FulfilmentButtons) != AutofillFulfilment.NewProject;
        ExistingProjectInfo.IsOpen = existing;
    }

    private void OnAutoSaveToggled(object sender, RoutedEventArgs e)
    {
        if (AutoSaveThresholdBox is not null)
            AutoSaveThresholdBox.IsEnabled = AutoSaveSwitch.IsOn;
    }

    private void OnPostProcessingToggled(object sender, RoutedEventArgs e)
    {
        if (MaxDpiBox is not null)
            MaxDpiBox.IsEnabled = PostProcessingSwitch.IsOn;
    }

    private bool TryParseProjectSizes(out IReadOnlyList<int>? sizes)
    {
        sizes = null;
        if (_order.Quantity <= 612 || string.IsNullOrWhiteSpace(ProjectSizesBox.Text)) return true;

        var parsed = new List<int>();
        foreach (var part in ProjectSizesBox.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out var value) || value is < 1 or > 612) return false;
            parsed.Add(value);
        }

        if (parsed.Count == 0 || parsed.Sum() != _order.Quantity) return false;
        sizes = parsed;
        return true;
    }

    private static T SelectedEnum<T>(ComboBox box) where T : struct, Enum =>
        Enum.Parse<T>(((ComboBoxItem)box.SelectedItem).Tag?.ToString() ?? string.Empty);

    private static T SelectedEnum<T>(RadioButtons buttons) where T : struct, Enum =>
        Enum.Parse<T>(((RadioButton)buttons.SelectedItem).Tag?.ToString() ?? string.Empty);

    private static bool IsWholeNumberInRange(double value, int minimum, int maximum) =>
        !double.IsNaN(value) && value >= minimum && value <= maximum && value == Math.Truncate(value);

    private static string? NullIfWhiteSpace(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string YesNo(bool value) => value ? "yes" : "no";
}
