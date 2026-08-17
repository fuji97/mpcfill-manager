using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using Windows.Storage.Pickers;

namespace MpcOrderManager.Views;

/// <summary>
/// Imports many cards at once from pasted text, CSV, or Google Drive file share links. Unlike
/// <see cref="ImageSearchDialog"/>, there is no per-line confirmation grid — every line is
/// auto-resolved to its top search result (or, for CSV/Drive links, an exact pinned id), and the
/// user reviews/corrects the outcome afterward in the main card grid, same as any other loaded
/// group. Follows the same caller-commits pattern as <see cref="ImageSearchDialog"/>: this dialog
/// only exposes <see cref="GroupName"/>/<see cref="ResolvedSlots"/>, the caller applies them via
/// <see cref="MainViewModel.ImportBatch"/> after <c>ShowAsync()</c> returns Primary.
/// </summary>
public sealed partial class BatchImportDialog : ContentDialog
{
    private readonly MainViewModel _viewModel;
    private readonly nint _hwnd;
    private readonly Notifier _state = new();
    private bool _isUpdatingDestination;

    public BatchImportDialog(MainViewModel viewModel, nint hwnd)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _hwnd = hwnd;

        foreach (var name in _viewModel.GroupedCards.Select(g => g.SourceFile))
        {
            GroupBox.Items.Add(name);
        }
    }

    public string GroupName { get; private set; } = string.Empty;

    public IReadOnlyList<CardSlot> ResolvedSlots { get; private set; } = [];

    private string? ResolveGroupName()
    {
        var newName = NewGroupBox.Text.Trim();
        if (newName.Length > 0)
        {
            return newName;
        }

        return GroupBox.SelectedItem as string;
    }

    private string CurrentInput => ModePivot.SelectedIndex switch
    {
        1 => CsvInputBox.Text,
        2 => UrlInputBox.Text,
        _ => TextInputBox.Text,
    };

    private void InvalidatePreview()
    {
        GroupName = string.Empty;
        ResolvedSlots = [];
        IsPrimaryButtonEnabled = false;
        _state.IsStatusOpen = false;
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e) => InvalidatePreview();

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => InvalidatePreview();

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingDestination || GroupBox.SelectedItem is null)
        {
            return;
        }

        _isUpdatingDestination = true;
        NewGroupBox.Text = string.Empty;
        _isUpdatingDestination = false;
        InvalidatePreview();
    }

    private void OnNewGroupTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingDestination)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(NewGroupBox.Text))
        {
            _isUpdatingDestination = true;
            GroupBox.SelectedIndex = -1;
            _isUpdatingDestination = false;
        }

        InvalidatePreview();
    }

    private async void OnPreviewClicked(object sender, RoutedEventArgs e)
    {
        var groupName = ResolveGroupName();
        if (string.IsNullOrWhiteSpace(groupName))
        {
            ShowStatus(InfoBarSeverity.Warning, "Choose a destination", "Pick an existing group or enter a name for a new one.");
            IsPrimaryButtonEnabled = false;
            return;
        }

        _state.IsResolving = true;
        PreviewButton.IsEnabled = false;
        IsPrimaryButtonEnabled = false;
        ShowStatus(InfoBarSeverity.Informational, "Finding card images", "This can take a moment for larger lists.");

        try
        {
            var mode = ModePivot.SelectedIndex;
            var warnings = new List<string>();

            if (mode == 2)
            {
                await ResolveUrlsAsync(groupName, warnings).ConfigureAwait(true);
            }
            else
            {
                await ResolveTextOrCsvAsync(mode, groupName, warnings).ConfigureAwait(true);
            }
        }
        catch (HttpRequestException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Could not reach mpcfill.com", ex.Message);
        }
        catch (System.Text.Json.JsonException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "mpcfill.com returned invalid data", ex.Message);
        }
        catch (InvalidDataException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Could not import those cards", ex.Message);
        }
        finally
        {
            _state.IsResolving = false;
            PreviewButton.IsEnabled = true;
        }
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        _state.StatusSeverity = severity;
        _state.StatusTitle = title;
        _state.StatusText = message;
        _state.IsStatusOpen = true;
    }

    private async Task ResolveTextOrCsvAsync(int mode, string groupName, List<string> warnings)
    {
        var input = CurrentInput;
        var parseResult = mode == 0 ? BatchImportParser.ParseText(input) : BatchImportParser.ParseCsv(input);
        warnings.AddRange(parseResult.Warnings);

        if (parseResult.Lines.Count == 0)
        {
            GroupName = string.Empty;
            ResolvedSlots = [];
            IsPrimaryButtonEnabled = false;
            var message = warnings.Count > 0
                ? string.Join(" ", warnings)
                : "Nothing to import — paste some lines first.";
            ShowStatus(InfoBarSeverity.Warning, "No cards to preview", message);
            return;
        }

        var resolver = new BatchImportResolver(_viewModel.Api);
        var resolveResult = await resolver
            .ResolveAsync(parseResult.Lines, _viewModel.CurrentSearchFilters, groupName)
            .ConfigureAwait(true);

        GroupName = groupName;
        ResolvedSlots = resolveResult.Resolved.Select(r => r.Slot).ToList();
        IsPrimaryButtonEnabled = ResolvedSlots.Count > 0;

        var summary = $"{resolveResult.Resolved.Count} of {parseResult.Lines.Count} line(s) resolved.";
        if (resolveResult.Unresolved.Count > 0)
        {
            summary += $" {resolveResult.Unresolved.Count} not found: "
                + string.Join(", ", resolveResult.Unresolved.Take(10).Select(u => u.Source.FrontQuery));
        }

        if (warnings.Count > 0)
        {
            summary += " " + string.Join(" ", warnings);
        }

        ShowStatus(
            resolveResult.Unresolved.Count > 0 || warnings.Count > 0
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Success,
            ResolvedSlots.Count == 1 ? "1 card ready to import" : $"{ResolvedSlots.Count} cards ready to import",
            summary);
    }

    /// <summary>
    /// Handles the URL mode: each line is either a Google Drive file share link (resolved
    /// directly to a pinned <see cref="CardSlot.FrontId"/>, no search needed) or a public deck
    /// URL from a supported site (Archidekt/Scryfall/CubeCobra/TappedOut/Moxfield), which is fetched, flattened
    /// to plain "quantity name" text, and resolved through the same
    /// <see cref="BatchImportParser"/>/<see cref="BatchImportResolver"/> pipeline as Text mode.
    /// </summary>
    private async Task ResolveUrlsAsync(string groupName, List<string> warnings)
    {
        var lines = CurrentInput.Split('\n')
            .Select(l => l.Trim().TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToList();

        if (lines.Count == 0)
        {
            GroupName = string.Empty;
            ResolvedSlots = [];
            IsPrimaryButtonEnabled = false;
            ShowStatus(InfoBarSeverity.Warning, "No links to preview", "Paste at least one supported link first.");
            return;
        }

        var slots = new List<CardSlot>();
        var deckTextLines = new List<string>();
        var unresolvedCount = 0;

        foreach (var url in lines)
        {
            if (BatchImportUrlResolver.IsFolderLink(url))
            {
                unresolvedCount++;
                warnings.Add(
                    "Folder links aren't supported — this would need a Google Drive API key this "
                    + "app doesn't have. Paste individual file links, or use Text/CSV import instead.");
                continue;
            }

            var driveId = BatchImportUrlResolver.TryExtractFileId(url);
            if (driveId is not null)
            {
                slots.Add(new CardSlot { FrontId = driveId, FrontName = driveId, SourceFile = groupName });
                continue;
            }

            var deckMatch = DeckSiteImporter.Match(url);
            if (deckMatch is null)
            {
                unresolvedCount++;
                warnings.Add($"Not a recognised Drive file link or supported deck URL: \"{url}\".");
                continue;
            }

            try
            {
                var deck = await DeckSiteImporter.FetchAsync(_viewModel.Api.Http, deckMatch).ConfigureAwait(true);
                deckTextLines.Add(deck.DeckText);
            }
            catch (NotSupportedException ex)
            {
                unresolvedCount++;
                warnings.Add(ex.Message);
            }
            catch (HttpRequestException ex)
            {
                unresolvedCount++;
                warnings.Add($"Could not fetch {DeckSiteImporter.DisplayName(deckMatch.Site)} deck: {ex.Message}");
            }
        }

        var driveLinkCount = slots.Count;

        if (deckTextLines.Count > 0)
        {
            var parseResult = BatchImportParser.ParseText(string.Join('\n', deckTextLines));
            warnings.AddRange(parseResult.Warnings);

            if (parseResult.Lines.Count > 0)
            {
                var resolver = new BatchImportResolver(_viewModel.Api);
                var resolveResult = await resolver
                    .ResolveAsync(parseResult.Lines, _viewModel.CurrentSearchFilters, groupName)
                    .ConfigureAwait(true);

                slots.AddRange(resolveResult.Resolved.Select(r => r.Slot));
                unresolvedCount += resolveResult.Unresolved.Count;
            }
        }

        GroupName = groupName;
        ResolvedSlots = slots;
        IsPrimaryButtonEnabled = slots.Count > 0;

        var summary = deckTextLines.Count > 0
            ? $"{slots.Count} card(s) resolved ({driveLinkCount} from Drive link(s), {slots.Count - driveLinkCount} from deck link(s))."
            : $"{slots.Count} of {lines.Count} link(s) resolved.";

        if (unresolvedCount > 0)
        {
            summary += $" {unresolvedCount} entr{(unresolvedCount == 1 ? "y" : "ies")} could not be used.";
        }

        if (warnings.Count > 0)
        {
            summary += " " + string.Join(" ", warnings.Distinct());
        }

        ShowStatus(
            unresolvedCount > 0 || warnings.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
            slots.Count == 1 ? "1 card ready to import" : $"{slots.Count} cards ready to import",
            summary);
    }

    private async void OnLoadCsvFileClicked(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".csv");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        CsvInputBox.Text = await Windows.Storage.FileIO.ReadTextAsync(file);
    }

    public sealed class Notifier : ObservableObject
    {
        private bool _isResolving;
        private bool _isStatusOpen;
        private string _statusTitle = string.Empty;
        private string _statusText = string.Empty;
        private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;

        public bool IsResolving
        {
            get => _isResolving;
            set
            {
                if (SetProperty(ref _isResolving, value))
                {
                    OnPropertyChanged(nameof(PreviewButtonText));
                }
            }
        }

        public string PreviewButtonText => IsResolving ? "Finding cards…" : "Preview cards";
        public bool IsStatusOpen { get => _isStatusOpen; set => SetProperty(ref _isStatusOpen, value); }
        public string StatusTitle { get => _statusTitle; set => SetProperty(ref _statusTitle, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
        public InfoBarSeverity StatusSeverity { get => _statusSeverity; set => SetProperty(ref _statusSeverity, value); }
    }
}
