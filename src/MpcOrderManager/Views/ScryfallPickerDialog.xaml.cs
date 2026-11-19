using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

public enum ScryfallPickerMode
{
    /// <summary>Adds a new card: "Find MPC art" or "Use Scryfall image".</summary>
    Add,

    /// <summary>Binds the selected cards: "Bind N cards".</summary>
    Bind,
}

/// <summary>Which add-mode button closed the picker; bind mode has only one action.</summary>
public enum ScryfallPickerAction
{
    FindMpcArt,
    UseScryfallImage,
}

/// <summary>A card or printing tile; images load straight from <c>*.scryfall.io</c>, which is not rate limited.</summary>
public sealed partial class ScryfallTile : ObservableObject
{
    private readonly string? _frontUrl;
    private readonly string? _backUrl;
    private readonly ScryfallClient _client;
    private readonly int _displayWidth;
    private BitmapImage? _front;
    private BitmapImage? _back;
    private bool _showingBack;

    [ObservableProperty] public partial BitmapImage? Image { get; set; }

    public ScryfallTile(ScryfallCard card, bool small, ScryfallClient client)
    {
        Card = card;
        _client = client;
        _frontUrl = small ? card.FrontImageUris?.Small : card.FrontImageUris?.Normal;
        _displayWidth = small ? 94 : 146; // the tile widths in ScryfallPickerDialog.xaml
        _backUrl = card.ImageUris is null && card.CardFaces is [_, { ImageUris: { } back }, ..] ? back.Normal : null;
        _ = ShowFaceAsync();
    }

    public ScryfallCard Card { get; }

    public Visibility FlipVisibility => _backUrl is null ? Visibility.Collapsed : Visibility.Visible;

    [RelayCommand]
    private void Flip()
    {
        _showingBack = !_showingBack;
        _ = ShowFaceAsync();
    }

    private async Task ShowFaceAsync()
    {
        var showingBack = _showingBack;
        var image = showingBack ? _back : _front;
        if (image is null)
        {
            image = await ScryfallImageLoader.LoadAsync(_client, showingBack ? _backUrl : _frontUrl, _displayWidth);
            if (showingBack) _back = image; else _front = image;
        }

        if (_showingBack == showingBack) Image = image;
    }
}

/// <summary>
/// Scryfall card picker: a debounced Scryfall-syntax search shows one tile per card; selecting
/// a card loads its printings (newest first) into the strip below, and the chosen printing is
/// the result. Add mode offers "Find MPC art"/"Use Scryfall image"; bind mode "Bind N cards".
/// </summary>
public sealed partial class ScryfallPickerDialog : ContentDialog
{
    private readonly ScryfallClient _scryfall;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchDebounceTimer;
    private CancellationTokenSource? _cancellation;
    private ScryfallSearchPage _lastPage = ScryfallSearchPage.Empty;
    private ScryfallSearchPage _lastPrintingsPage = ScryfallSearchPage.Empty;
    private Func<Task>? _retry;

    public ScryfallPickerDialog(MainViewModel viewModel, ScryfallPickerMode mode, int bindCount = 0, string? seedQuery = null)
    {
        InitializeComponent();
        _scryfall = viewModel.Scryfall;

        if (mode == ScryfallPickerMode.Add)
        {
            PrimaryButtonText = "Find MPC art";
            SecondaryButtonText = "Use Scryfall image";
        }
        else
        {
            PrimaryButtonText = bindCount == 1 ? "Bind 1 card" : $"Bind {bindCount} cards";
        }

        _searchDebounceTimer = DispatcherQueue.CreateTimer();
        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(400);
        _searchDebounceTimer.IsRepeating = false;
        _searchDebounceTimer.Tick += OnSearchDebounceTimerTick;

        if (!string.IsNullOrWhiteSpace(seedQuery))
        {
            // The text change starts the debounced search; selected so typing replaces it.
            Loaded += (_, _) =>
            {
                QueryBox.Text = seedQuery;
                QueryBox.SelectAll();
            };
        }

        Unloaded += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Tick -= OnSearchDebounceTimerTick;
            _cancellation?.Cancel();
            _cancellation?.Dispose();
        };
    }

    public ObservableCollection<ScryfallTile> Results { get; } = [];

    public ObservableCollection<ScryfallTile> Printings { get; } = [];

    /// <summary>The chosen printing; null until one is selected.</summary>
    public ScryfallCard? SelectedPrinting { get; private set; }

    /// <summary>Add mode: <see cref="ScryfallPickerAction.FindMpcArt"/> unless "Use Scryfall image" closed the dialog.</summary>
    public ScryfallPickerAction Action { get; private set; }

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
        Action = ScryfallPickerAction.UseScryfallImage;

    private void OnQueryBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private async void OnSearchDebounceTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        var query = QueryBox.Text.Trim();
        if (query.Length == 0)
        {
            Restart();
            Results.Clear();
            ClearPrintings();
            ShowState("Type a card name");
            return;
        }

        await RunAsync(() => SearchAsync(query));
    }

    private async Task SearchAsync(string query)
    {
        var token = Restart();
        Results.Clear();
        ClearPrintings();
        LoadMoreButton.Visibility = Visibility.Collapsed;

        var page = await _scryfall.SearchAsync(query, ScryfallUnique.Cards, token).ConfigureAwait(true);
        if (token.IsCancellationRequested) return;
        ShowPage(page);
        if (Results.Count == 0) ShowState("No cards found");
    }

    private async void OnLoadMoreClicked(object sender, RoutedEventArgs e)
    {
        var page = _lastPage;
        await RunAsync(async () =>
        {
            var token = Restart();
            var next = await _scryfall.GetNextPageAsync(page, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested) ShowPage(next);
        });
    }

    private void ShowPage(ScryfallSearchPage page)
    {
        _lastPage = page;
        foreach (var card in page.Data)
        {
            Results.Add(new ScryfallTile(card, small: false, _scryfall));
        }

        LoadMoreButton.Visibility = page.HasMore ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCardSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not ScryfallTile { Card: var card })
        {
            return;
        }

        // oracleid: matches every printing of the card; an exact-name search is the fallback.
        var query = card.OracleId is { } oracleId ? $"oracleid:{oracleId}" : $"!\"{card.Name}\"";
        await RunAsync(async () =>
        {
            var token = Restart();
            ClearPrintings();
            var page = await _scryfall.SearchAsync(query, ScryfallUnique.Prints, token).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            ShowPrintingsPage(page);

            // Newest printing preselected, so a card pick alone is enough to continue.
            PrintingsStrip.SelectedIndex = Printings.Count > 0 ? 0 : -1;
        });
    }

    private async void OnMorePrintingsClicked(object sender, RoutedEventArgs e)
    {
        var page = _lastPrintingsPage;
        await RunAsync(async () =>
        {
            var token = Restart();
            var next = await _scryfall.GetNextPageAsync(page, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested) ShowPrintingsPage(next);
        });
    }

    private void ShowPrintingsPage(ScryfallSearchPage page)
    {
        _lastPrintingsPage = page;
        foreach (var printing in page.Data)
        {
            Printings.Add(new ScryfallTile(printing, small: true, _scryfall));
        }

        MorePrintingsButton.Visibility = page.HasMore ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPrintingSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectedPrinting();

    private void UpdateSelectedPrinting()
    {
        SelectedPrinting = (PrintingsStrip.SelectedItem as ScryfallTile)?.Card;
        PrintingCaption.Text = SelectedPrinting is { } printing
            ? ScryfallCardText.PrintingCaption(printing)
            : "Select a card to see its printings.";
        IsPrimaryButtonEnabled = SelectedPrinting is not null;
        IsSecondaryButtonEnabled = SelectedPrinting?.FrontImageUris?.Png is not null;
    }

    private void ClearPrintings()
    {
        Printings.Clear();
        MorePrintingsButton.Visibility = Visibility.Collapsed;
        UpdateSelectedPrinting();
    }

    private async void OnRetryClicked(object sender, RoutedEventArgs e)
    {
        if (_retry is { } retry)
        {
            await RunAsync(retry);
        }
    }

    /// <summary>Runs one Scryfall request with the busy/error states; errors offer Retry.</summary>
    private async Task RunAsync(Func<Task> operation)
    {
        _retry = operation;
        ShowState(null);
        Progress.IsActive = true;
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer search or the dialog closed.
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
        {
            ShowState($"Scryfall could not be reached: {ex.Message}", retry: true);
        }
        finally
        {
            Progress.IsActive = false;
        }
    }

    /// <summary>Cancels the previous request; returns the token for the next one.</summary>
    private CancellationToken Restart()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        return _cancellation.Token;
    }

    private void ShowState(string? text, bool retry = false)
    {
        StatePanel.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        StateText.Text = text ?? string.Empty;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }
}
