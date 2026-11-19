using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ImageCache _imageCache = new();
    private readonly MpcFillApiClient _api = new();
    private readonly SearchFiltersStore _searchFiltersStore;
    private readonly AppSettingsStore _appSettingsStore;
    private AppSettings _appSettings;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _quickSearchDebounceTimer;
    private readonly Dictionary<string, MpcCardInfo> _cardInfoById = new(StringComparer.Ordinal);
    private readonly HashSet<CardSlotViewModel> _selectionObservedCards = [];
    private CancellationTokenSource? _validationCts;
    private int _validationVersion;
    private string _appliedQuickSearchText = string.Empty;

    // Set while a project/session is applied, so loading never marks it dirty.
    private bool _applyingProject;
    private int _changeCount;

    /// <summary>Raised after every change to saved project content; drives the session autosave.</summary>
    public event EventHandler? ProjectChanged;

    // Partial properties (not fields) so the CsWinRT generators emit correct WinRT marshalling.
    [ObservableProperty] public partial string Status { get; set; } = "Open one or more MPC Autofill order XML files to begin.";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? CardbackId { get; set; }
    [ObservableProperty] public partial string? CustomCardbackImagePath { get; set; }
    [ObservableProperty] public partial string? CardbackName { get; set; }
    [ObservableProperty] public partial string? CardbackQuery { get; set; }
    [ObservableProperty] public partial string Stock { get; set; } = OrderDetails.DefaultStock;
    [ObservableProperty] public partial bool Foil { get; set; }
    [ObservableProperty] public partial int MissingCount { get; set; }
    [ObservableProperty] public partial bool HasMissingGlobalCardback { get; set; }
    [ObservableProperty] public partial bool HasCards { get; set; }
    [ObservableProperty] public partial bool ShowOnlyCustomBacks { get; set; }
    [ObservableProperty] public partial bool ShowOnlyInvalidCards { get; set; }
    [ObservableProperty] public partial string QuickSearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasAppliedGlobalFilters { get; set; }
    [ObservableProperty] public partial int InvalidCardCount { get; set; }
    [ObservableProperty] public partial bool IsDirty { get; set; }

    /// <summary>
    /// The last filters used in <see cref="Views.ImageSearchDialog"/>. They are cached locally
    /// so both the global dialog and image pickers restore them after an app restart.
    /// </summary>
    private SearchFilters _currentSearchFilters = SearchFilters.Default;
    public SearchFilters CurrentSearchFilters
    {
        get => _currentSearchFilters;
        set
        {
            _currentSearchFilters = value;
            _searchFiltersStore.Save(value);
        }
    }

    public MainViewModel(DispatcherQueue dispatcher, SearchFiltersStore? searchFiltersStore = null, AppSettingsStore? appSettingsStore = null)
    {
        _dispatcher = dispatcher;
        _quickSearchDebounceTimer = _dispatcher.CreateTimer();
        _quickSearchDebounceTimer.Interval = TimeSpan.FromMilliseconds(250);
        _quickSearchDebounceTimer.Tick += OnQuickSearchDebounceTimerTick;
        _searchFiltersStore = searchFiltersStore ?? new SearchFiltersStore();
        _appSettingsStore = appSettingsStore ?? new AppSettingsStore();
        _appSettings = _appSettingsStore.Load();
        CardLayout = new CardLayoutViewModel(_appSettings.CardSizeStep);
        CardLayout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(CardLayoutViewModel.SizeStep)) return;
            _appSettings = _appSettings with { CardSizeStep = CardLayout.SizeStep };
            _appSettingsStore.Save(_appSettings);
        };
        Cards.CollectionChanged += (_, _) =>
        {
            SynchronizeSelectionObservers();
            unchecked { _validationVersion++; }
            HasCards = Cards.Count > 0;
            MarkDirty();
            OnPropertyChanged(nameof(Bracket));
            OnPropertyChanged(nameof(Quantity));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsOversize));
            OnPropertyChanged(nameof(OversizeVisibility));
            OnPropertyChanged(nameof(OversizeMessage));
            NotifySelectionChanged();
            RefreshDisplayedCards();
        };
    }

    public ObservableCollection<CardSlotViewModel> Cards { get; } = [];

    /// <summary>Card size and group width shared by every tile and group template.</summary>
    public CardLayoutViewModel CardLayout { get; }

    /// <summary>Every group that currently exists (has cards or was created explicitly), in group order.</summary>
    public IEnumerable<string> GroupNames =>
        _groupOrder.Where(group => _explicitGroups.Contains(group) || Cards.Any(card => card.SourceFile == group));

    /// <summary>
    /// What the grid actually shows: every card, or (when <see cref="ShowOnlyCustomBacks"/> is
    /// on) only the slots carrying a per-card back override, flipped to their back face.
    /// </summary>
    public ObservableCollection<CardSlotViewModel> DisplayedCards { get; } = [];

    /// <summary>
    /// <see cref="DisplayedCards"/> grouped by <see cref="CardSlotViewModel.SourceFile"/>, in
    /// first-seen order, one collapsible section per source XML. Groups are reused by
    /// <see cref="CardSlot"/>.SourceFile across rebuilds so <see cref="CardGroupViewModel.IsExpanded"/>
    /// survives deletes, filter toggles, and loading more files.
    /// </summary>
    public ObservableCollection<CardGroupViewModel> GroupedCards { get; } = [];

    private readonly Dictionary<string, CardGroupViewModel> _groupsBySourceFile = new(StringComparer.Ordinal);

    /// <summary>
    /// Source-file names for groups the user created explicitly (via <see cref="CreateGroup"/>)
    /// rather than by loading an XML. Kept separately from <see cref="_groupsBySourceFile"/>
    /// because <see cref="RebuildGroups"/> otherwise drops any group with zero cards in it — an
    /// explicit group must survive being empty until the user deletes it.
    /// </summary>
    private readonly HashSet<string> _explicitGroups = new(StringComparer.Ordinal);

    // Empty explicit groups have no physical cards, so their user-chosen order needs its own
    // record instead of being inferred from the flat slot list.
    private readonly List<string> _groupOrder = [];

    /// <summary>Shared with previews outside the grid so they hit the same on-disk thumbnails.</summary>
    public ImageCache ImageCache => _imageCache;

    /// <summary>Shared client instance, exposed so batch import can build its own resolver against it.</summary>
    public MpcFillApiClient Api => _api;

    /// <summary>
    /// Metadata for a Drive id as last reported by mpcfill.com, or null if it hasn't been
    /// looked up yet (or the id isn't recognised by the API).
    /// </summary>
    public MpcCardInfo? GetCardInfo(string driveId) =>
        _cardInfoById.TryGetValue(driveId, out var info) ? info : null;

    /// <summary>Gets catalogue metadata for a selected placeholder so exports retain its name.</summary>
    public async Task<MpcCardInfo?> LookupCardInfoAsync(string driveId, CancellationToken cancellationToken = default)
    {
        if (_cardInfoById.TryGetValue(driveId, out var cached))
        {
            return cached;
        }

        var result = await _api.LookupAsync([driveId], progress: null, cancellationToken).ConfigureAwait(true);
        foreach (var (id, info) in result.Found)
        {
            _cardInfoById[id] = info;
        }

        return result.Found.TryGetValue(driveId, out var found) ? found : null;
    }

    /// <summary>The order-level back can only be shown once a file has supplied one.</summary>
    public bool HasCardback => !string.IsNullOrWhiteSpace(CardbackId);

    /// <summary>True when the global back is a user-supplied local image rather than a Drive id.</summary>
    public bool HasCustomCardback => !string.IsNullOrWhiteSpace(CustomCardbackImagePath);

    /// <summary>
    /// Points the global back at a local file and, together, the placeholder identity it
    /// "pretends to be" — mirrors <see cref="CardSlotViewModel.SetCustomImageWithPlaceholder"/>
    /// for the order-level back.
    /// </summary>
    public void SetCustomCardback(string path, string placeholderId, string? placeholderName, string? placeholderQuery)
    {
        CustomCardbackImagePath = path;
        CardbackId = placeholderId;
        CardbackName = string.IsNullOrWhiteSpace(placeholderName) ? placeholderId : placeholderName;
        CardbackQuery = placeholderQuery;
    }

    /// <summary>Searches mpcfill.com's catalogue for alternate art. See <see cref="MpcFillApiClient.SearchAsync"/>.</summary>
    public Task<IReadOnlyList<string>> SearchImagesAsync(
        string query,
        SearchFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        filters ??= CurrentSearchFilters;
        return _api.SearchAsync(query, filters.AllowedCardTypes, filters, cancellationToken);
    }

    /// <summary>Full cardback catalogue from mpcfill.com. See <see cref="MpcFillApiClient.GetCardbacksAsync"/>.</summary>
    public Task<IReadOnlyList<string>> GetCardbacksAsync(
        SearchFilters? filters = null,
        CancellationToken cancellationToken = default) =>
        _api.GetCardbacksAsync(filters, cancellationToken);

    /// <summary>Source picker options. See <see cref="MpcFillApiClient.GetSourcesAsync"/>.</summary>
    public Task<IReadOnlyList<SourceOption>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
        _api.GetSourcesAsync(cancellationToken);

    /// <summary>Tag picker options. See <see cref="MpcFillApiClient.GetTagsAsync"/>.</summary>
    public Task<IReadOnlyList<TagOption>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        _api.GetTagsAsync(cancellationToken);

    /// <summary>
    /// Starts the filter-catalogue requests during app startup. Failures are intentionally
    /// non-fatal: a dialog can retry through the normal getters when it is opened later.
    /// </summary>
    public async Task PreloadFilterCatalogAsync()
    {
        try
        {
            await Task.WhenAll(_api.GetSourcesAsync(), _api.GetTagsAsync()).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Startup must remain usable when mpcfill.com is offline or slow.
        }
    }

    public List<string> LoadedFiles { get; } = [];

    /// <summary>
    /// Display names of successfully loaded source files, kept only as project provenance.
    /// New projects intentionally never persist users' full local paths.
    /// </summary>
    public List<string> LoadedFilePaths { get; } = [];

    public string[] StockOptions => OrderDetails.KnownStocks;

    public int Quantity => Cards.Count;

    public int Bracket => BracketCalculator.ForQuantity(Quantity);

    public string SummaryText => Cards.Count == 0
        ? "No cards loaded"
        : $"{Quantity} card{(Quantity == 1 ? "" : "s")} · bracket {Bracket}"
          + (BracketCalculator.ExceedsMaxSize(Quantity)
              ? $" · EXCEEDS MPC MAX ({BracketCalculator.ProjectMaxSize})"
              : string.Empty);

    public bool HasMissing => MissingCount > 0;

    public bool HasInvalidCards => HasAppliedGlobalFilters && InvalidCardCount > 0;

    public Visibility InvalidCardsVisibility => HasInvalidCards ? Visibility.Visible : Visibility.Collapsed;

    public bool CanExport => HasCards && !HasMissingGlobalCardback && !IsBusy;

    public bool CanEdit => !IsBusy;

    public bool CanSaveProject => HasCards && !IsBusy;

    /// <summary>Number of cards selected across all source-file sections.</summary>
    public int SelectedCardCount => Cards.Count(card => card.IsSelected);

    /// <summary>Whether selection-specific workspace actions should be displayed.</summary>
    public Visibility SelectedCardsVisibility => SelectedCardCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Text for the destructive selection action, including the current count.</summary>
    public string RemoveSelectedLabel => $"Remove {SelectedCardCount} selected";

    public string MissingMessage => HasMissingGlobalCardback
        ? $"{MissingCount} card image id(s) are not recognised by mpcfill.com. The global card back is missing and must be replaced before export."
        : $"{MissingCount} card image id(s) are not recognised by mpcfill.com — likely dead Google Drive links.";

    /// <summary>An order past 612 cards cannot be submitted as a single MPC project.</summary>
    public bool IsOversize => BracketCalculator.ExceedsMaxSize(Quantity);

    public Visibility OversizeVisibility => IsOversize ? Visibility.Visible : Visibility.Collapsed;

    public string OversizeMessage =>
        $"{Quantity} cards exceeds the {BracketCalculator.ProjectMaxSize}-card maximum for one MPC project. "
        + $"Remove at least {Quantity - BracketCalculator.ProjectMaxSize} card(s), or split into separate orders.";

    // Exposed as Visibility rather than bool because x:Bind cannot use a converter at the
    // root of a Window (a Window is not a FrameworkElement).
    public Visibility MissingVisibility => HasMissing ? Visibility.Visible : Visibility.Collapsed;

    private void SynchronizeSelectionObservers()
    {
        foreach (var card in _selectionObservedCards.Where(card => !Cards.Contains(card)).ToList())
        {
            card.PropertyChanged -= OnCardPropertyChanged;
            _selectionObservedCards.Remove(card);
        }

        foreach (var card in Cards.Where(card => _selectionObservedCards.Add(card)))
        {
            card.PropertyChanged += OnCardPropertyChanged;
        }
    }

    private void OnCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardSlotViewModel.IsSelected))
        {
            NotifySelectionChanged();
        }
        else if (e.PropertyName == nameof(CardSlotViewModel.Slot))
        {
            MarkDirty();
        }
    }

    private void MarkDirty()
    {
        if (_applyingProject) return;
        unchecked { _changeCount++; }
        IsDirty = true;
        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True when there are no cards and no user-created groups: nothing worth restoring.</summary>
    public bool IsEmpty => Cards.Count == 0 && _explicitGroups.Count == 0;

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCardCount));
        OnPropertyChanged(nameof(SelectedCardsVisibility));
        OnPropertyChanged(nameof(RemoveSelectedLabel));
    }

    public Visibility EmptyStateVisibility =>
        HasCards || GroupedCards.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Commits the home filter dialog's working copy and starts a fresh validation pass.</summary>
    public void ApplyGlobalFilters(SearchFilters filters)
    {
        CurrentSearchFilters = filters;
        HasAppliedGlobalFilters = true;
        _ = ValidateAgainstApiAsync();
    }

    /// <summary>
    /// Loads orders and merges them. When the files disagree on the global cardback the
    /// caller is asked to choose via <paramref name="resolveCardback"/>. A path present in
    /// <paramref name="groupNames"/> loads into that group instead of one named after the file.
    /// </summary>
    public async Task LoadFilesAsync(
        IReadOnlyList<string> paths,
        Func<IReadOnlyList<CardbackOption>, Task<CardbackOption?>> resolveCardback,
        IReadOnlyDictionary<string, string>? groupNames = null)
    {
        if (paths.Count == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var orders = new List<MpcOrder>();
            var failures = new List<string>();

            foreach (var path in paths)
            {
                try
                {
                    var loaded = await Task.Run(() => OrderXmlSerializer.LoadSkippingInvalidSlots(path)).ConfigureAwait(true);
                    if (groupNames is not null && groupNames.TryGetValue(path, out var groupName))
                    {
                        foreach (var slot in loaded.Order.Slots) slot.SourceFile = groupName;
                        loaded.Order.SourceFiles.Clear();
                        loaded.Order.SourceFiles.Add(groupName);
                    }

                    orders.Add(loaded.Order);
                    if (loaded.SkippedSlotReferences > 0)
                    {
                        failures.Add($"{Path.GetFileName(path)}: skipped {loaded.SkippedSlotReferences} invalid slot reference(s)");
                    }
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }

            if (orders.Count == 0)
            {
                Status = failures.Count > 0
                    ? "Could not read: " + string.Join("; ", failures)
                    : "Nothing loaded.";
                return;
            }

            // Include what is already on screen so opening more files adds to the order.
            if (Cards.Count > 0)
            {
                orders.Insert(0, BuildCurrentOrder());
            }

            var options = OrderMerger.FindCardbackOptions(orders);
            var chosen = options.Count switch
            {
                0 => null,
                1 => options[0],
                _ => await resolveCardback(options).ConfigureAwait(true),
            };

            if (options.Count > 1 && chosen is null)
            {
                Status = "Merge cancelled.";
                return;
            }

            MpcOrder merged;
            try
            {
                merged = OrderMerger.Merge(orders, chosen, new OrderDetails { Stock = Stock, Foil = Foil });
            }
            catch (UnsupportedCardbackMergeException ex)
            {
                Status = $"Cannot merge: {ex.Message}";
                return;
            }

            CardbackId = merged.CardbackId;
            CustomCardbackImagePath = merged.CustomCardbackImagePath;
            CardbackName = merged.CardbackName;
            CardbackQuery = merged.CardbackQuery;
            ReplaceCards(merged.Slots);

            LoadedFiles.Clear();
            LoadedFiles.AddRange(merged.SourceFiles);

            // Newly opened paths, plus whatever was already tracked for cards carried over
            // from the current screen (BuildCurrentOrder above has no path of its own to add).
            LoadedFilePaths.AddRange(paths.Select(path =>
                groupNames is not null && groupNames.TryGetValue(path, out var groupName)
                    ? groupName
                    : Path.GetFileName(path) ?? path));

            Status = $"Loaded {merged.Quantity} cards from {merged.SourceFiles.Count} file(s)."
                     + (failures.Count > 0 ? " " + string.Join("; ", failures) : string.Empty);

            _ = ValidateAgainstApiAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Cross-checks every id against mpcfill.com and flags ones it does not recognise.</summary>
    public async Task ValidateAgainstApiAsync()
    {
        _validationCts?.Cancel();
        _validationCts?.Dispose();
        var cts = _validationCts = new CancellationTokenSource();
        var version = _validationVersion;
        var cards = Cards.ToList();
        var cardbackId = CardbackId;
        var hasCustomCardback = HasCustomCardback;

        try
        {
            var ids = cards.Where(c => !c.Slot.HasCustomFrontImage).Select(c => c.Slot.FrontId)
                .Concat(cards.Where(c => c.Slot.BackId is not null && !c.Slot.HasCustomBackImage).Select(c => c.Slot.BackId!))
                .Append(!hasCustomCardback && !string.IsNullOrWhiteSpace(cardbackId) ? cardbackId : null)
                .OfType<string>()
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (ids.Count == 0)
            {
                if (version == _validationVersion && !cts.IsCancellationRequested)
                {
                    foreach (var card in cards)
                    {
                        card.IsMissingFromApi = false;
                        card.IsBackMissingFromApi = false;
                        card.FrontInvalidReason = null;
                        card.BackInvalidReason = null;
                    }
                    MissingCount = 0;
                    InvalidCardCount = 0;
                    HasMissingGlobalCardback = false;
                }
                return;
            }

            var result = await _api.LookupAsync(ids, progress: null, cancellationToken: cts.Token).ConfigureAwait(true);
            if (version != _validationVersion || cts.IsCancellationRequested)
                return;
            var missing = result.Missing.ToHashSet(StringComparer.Ordinal);

            foreach (var (id, info) in result.Found)
            {
                _cardInfoById[id] = info;
            }

            foreach (var card in cards)
            {
                // A custom front image is never looked up against Drive — there is nothing to
                // report as missing.
                card.IsMissingFromApi = !card.Slot.HasCustomFrontImage && missing.Contains(card.Slot.FrontId);
                card.IsBackMissingFromApi = !card.Slot.HasCustomBackImage && card.Slot.BackId is not null && missing.Contains(card.Slot.BackId);
                if (HasAppliedGlobalFilters)
                {
                    card.FrontInvalidReason = ValidationReason("Front", card.Slot.HasCustomFrontImage, card.Slot.FrontId, card.IsMissingFromApi, result.Found);
                    card.BackInvalidReason = card.Slot.BackId is null && !card.Slot.HasCustomBackImage
                        ? null
                        : ValidationReason("Back", card.Slot.HasCustomBackImage, card.Slot.BackId ?? string.Empty, card.IsBackMissingFromApi, result.Found);
                }
                else
                {
                    card.FrontInvalidReason = null;
                    card.BackInvalidReason = null;
                }
            }

            HasMissingGlobalCardback = !hasCustomCardback
                && !string.IsNullOrWhiteSpace(cardbackId)
                && missing.Contains(cardbackId);
            MissingCount = cards.Sum(c => (c.IsMissingFromApi ? 1 : 0) + (c.IsBackMissingFromApi ? 1 : 0))
                + (HasMissingGlobalCardback ? 1 : 0);
            InvalidCardCount = HasAppliedGlobalFilters ? cards.Count(c => c.IsInvalid) : 0;
            RefreshDisplayedCards();
            if (MissingCount > 0)
            {
                Status = $"{Quantity} cards · {MissingCount} id(s) not found on mpcfill.com (dead links).";
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer working-set revision superseded this result.
        }
        catch (Exception)
        {
            // Validation is a nicety; offline use must still work.
        }
    }

    private string? ValidationReason(string face, bool isCustomImage, string id, bool isMissing, IReadOnlyDictionary<string, MpcCardInfo> found)
    {
        if (isCustomImage) return null;
        if (isMissing) return $"{face}: not recognised by mpcfill.com.";
        if (!found.TryGetValue(id, out var info)) return $"{face}: metadata was not returned.";
        var violations = CardFilterValidator.GetViolations(info, CurrentSearchFilters);
        return violations.Count == 0 ? null : $"{face}: {string.Join("; ", violations)}.";
    }
    public void RemoveCards(IEnumerable<CardSlotViewModel> toRemove)
    {
        foreach (var card in toRemove.ToList())
        {
            card.CancelLoad();
            Cards.Remove(card);
        }

        Reindex();
        PruneProvenance();
        Status = $"{Quantity} card(s) remaining.";
    }

    /// <summary>
    /// Resets the view model to the same state it has on startup — empty cards, no
    /// global cardback, default stock/foil, no explicit groups, not dirty. Used by "New project"
    /// so it does not inherit a previous project's global settings.
    /// </summary>
    public void Reset()
    {
        // Drop every card and any in-flight loads before clearing dependent state.
        foreach (var card in Cards.ToList())
        {
            card.CancelLoad();
        }
        Cards.Clear();
        DisplayedCards.Clear();
        _explicitGroups.Clear();
        _groupOrder.Clear();
        _groupsBySourceFile.Clear();
        _cardInfoById.Clear();
        _selectionObservedCards.Clear();
        LoadedFiles.Clear();
        LoadedFilePaths.Clear();

        CardbackId = null;
        CustomCardbackImagePath = null;
        CardbackName = null;
        CardbackQuery = null;
        Stock = OrderDetails.DefaultStock;
        Foil = false;

        MissingCount = 0;
        InvalidCardCount = 0;
        HasMissingGlobalCardback = false;
        HasAppliedGlobalFilters = false;
        QuickSearchText = string.Empty;
        ShowOnlyCustomBacks = false;
        ShowOnlyInvalidCards = false;

        // Fresh state, no pending user changes.
        IsDirty = false;
        RebuildGroups();
        Status = "Open one or more MPC Autofill order XML files to begin.";
    }

    /// <summary>
    /// Creates a new, initially empty group — the same unit of organisation as loading an XML
    /// file, just with no cards in it yet. Returns false if <paramref name="name"/> is blank or
    /// already in use by another group.
    /// </summary>
    public bool CreateGroup(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || _groupsBySourceFile.ContainsKey(name) || _explicitGroups.Contains(name))
        {
            return false;
        }

        _explicitGroups.Add(name);
        _groupOrder.Add(name);
        RebuildGroups();
        MarkDirty();
        Status = $"Created group \"{name}\".";
        return true;
    }

    /// <summary>Removes every card in the group and, if it was created via <see cref="CreateGroup"/>, the group itself.</summary>
    public void DeleteGroup(string sourceFile)
    {
        var toRemove = Cards.Where(c => c.SourceFile == sourceFile).ToList();
        foreach (var card in toRemove)
        {
            card.CancelLoad();
            Cards.Remove(card);
        }

        _explicitGroups.Remove(sourceFile);
        _groupOrder.Remove(sourceFile);
        LoadedFiles.Remove(sourceFile);
        LoadedFilePaths.Remove(sourceFile);

        Reindex();
        RebuildGroups();
        MarkDirty();
        Status = $"Removed group \"{sourceFile}\" ({toRemove.Count} card(s)).";
    }

    /// <summary>
    /// Renames a group, rewriting <see cref="CardSlot.SourceFile"/> on every card currently in it.
    /// Returns false if <paramref name="newName"/> is blank, unchanged, or already in use by
    /// another group. Note: the old group's <see cref="CardGroupViewModel"/> (and its
    /// <see cref="CardGroupViewModel.IsExpanded"/> state) is dropped and a fresh one created under
    /// the new key by <see cref="RebuildGroups"/> — a rename does not preserve expand/collapse state.
    /// </summary>
    public bool RenameGroup(string oldName, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == oldName
            || _groupsBySourceFile.ContainsKey(newName) || _explicitGroups.Contains(newName))
        {
            return false;
        }

        foreach (var card in Cards.Where(c => c.SourceFile == oldName))
        {
            card.Slot.SourceFile = newName;
        }

        if (_explicitGroups.Remove(oldName))
        {
            _explicitGroups.Add(newName);
        }

        var orderIndex = _groupOrder.IndexOf(oldName);
        if (orderIndex >= 0)
        {
            _groupOrder[orderIndex] = newName;
        }

        var loadedIndex = LoadedFiles.IndexOf(oldName);
        if (loadedIndex >= 0)
        {
            LoadedFiles[loadedIndex] = newName;
            if (loadedIndex < LoadedFilePaths.Count)
                LoadedFilePaths[loadedIndex] = newName;
        }

        RebuildGroups();
        MarkDirty();
        Status = $"Renamed group \"{oldName}\" to \"{newName}\".";
        return true;
    }

    /// <summary>A new slot showing a Drive image; place it with <see cref="AddCardToGroup"/> or <see cref="AddCardAfter"/>.</summary>
    public static CardSlot NewDriveSlot(string driveId, string? name, string? query) =>
        new() { FrontId = driveId, FrontName = name ?? driveId, FrontQuery = query };

    /// <summary>A new slot showing a local front image with an optional search/export name.</summary>
    public static CardSlot NewLocalSlot(string customImagePath, string? customName) => new()
    {
        FrontId = string.Empty,
        FrontName = customName ?? Path.GetFileName(customImagePath),
        CustomFrontImagePath = customImagePath,
        CustomFrontName = customName,
    };

    /// <summary>Adds <paramref name="slot"/> at the end of <paramref name="sourceFile"/>.</summary>
    public void AddCardToGroup(string sourceFile, CardSlot slot)
    {
        slot.SourceFile = sourceFile;
        AddCard(slot, after: null);
    }

    /// <summary>
    /// Inserts <paramref name="slot"/> directly after <paramref name="after"/> in its group; at the
    /// group end when <paramref name="after"/> was removed while the image was being picked.
    /// </summary>
    public void AddCardAfter(CardSlotViewModel after, CardSlot slot)
    {
        slot.SourceFile = after.SourceFile;
        AddCard(slot, Cards.Contains(after) ? after : null);
    }

    private void AddCard(CardSlot slot, CardSlotViewModel? after)
    {
        var card = NewCard(slot);
        EnsureGroupIsOrdered(slot.SourceFile);
        ApplyCardOrder(after is null
            ? CardOrdering.InsertAtGroupEnd(Cards, [card], c => c.SourceFile, slot.SourceFile, _groupOrder)
            : CardOrdering.InsertAfter(Cards, new Dictionary<CardSlotViewModel, CardSlotViewModel> { [after] = card }));

        Reindex();
        Status = $"Added a card to \"{slot.SourceFile}\".";
        _ = ValidateAgainstApiAsync();
    }

    /// <summary>Adds a copy of every given card, carrying all its slot fields, directly after its original.</summary>
    public void DuplicateCards(IEnumerable<CardSlotViewModel> originals)
    {
        var copies = originals.Distinct().ToDictionary(card => card, card => NewCard(card.Slot.Clone()));
        if (copies.Count == 0)
        {
            return;
        }

        ApplyCardOrder(CardOrdering.InsertAfter(Cards, copies));

        Reindex();
        Status = $"Added {copies.Count} copy(ies).";
        _ = ValidateAgainstApiAsync();
    }

    /// <summary>
    /// Moves the given cards to the end of <paramref name="targetGroup"/>, keeping their relative
    /// order; cards already in that group stay where they are. A group left empty disappears
    /// unless it was created explicitly, the same as removing its cards.
    /// </summary>
    public void MoveCardsToGroup(IEnumerable<CardSlotViewModel> cards, string targetGroup)
    {
        var toMove = cards.Where(card => card.SourceFile != targetGroup).Distinct().ToList();
        if (toMove.Count == 0)
        {
            return;
        }

        // Ordered before rewriting SourceFile: the helper finds the target group by the old keys.
        var desired = CardOrdering.MoveToGroupEnd(Cards, toMove, card => card.SourceFile, targetGroup, _groupOrder);
        foreach (var card in toMove)
        {
            card.Slot.SourceFile = targetGroup;
        }

        EnsureGroupIsOrdered(targetGroup);
        ApplyCardOrder(desired);

        Reindex();
        PruneProvenance();
        // ApplyCardOrder raises no change when the flat order is already right, yet groups changed.
        RefreshDisplayedCards();
        IsDirty = true;
        Status = $"Moved {toMove.Count} card(s) to \"{targetGroup}\".";
    }

    private CardSlotViewModel NewCard(CardSlot slot) => new(slot, Cards.Count, _imageCache, _dispatcher, CardLayout);

    /// <summary>
    /// Appends every resolved slot from a batch import to one group in a single pass — unlike
    /// <see cref="AddCardToGroup"/>, does not call <see cref="ValidateAgainstApiAsync"/> per card.
    /// The search work has already happened in the batch import dialog before this is called.
    /// </summary>
    public void ImportBatch(string sourceFile, IReadOnlyList<CardSlot> resolvedSlots)
    {
        if (resolvedSlots.Count == 0)
        {
            return;
        }

        foreach (var slot in resolvedSlots)
        {
            slot.SourceFile = sourceFile;
            Cards.Add(NewCard(slot));
        }

        Reindex();
        Status = $"Imported {resolvedSlots.Count} card(s) into \"{sourceFile}\".";
        _ = ValidateAgainstApiAsync();
    }

    /// <summary>
    /// Saves the current working set as a self-contained <c>.mpcproj</c> — order data plus
    /// copies of every custom image in use, so reloading it never depends on the original
    /// source files or custom images still being at their original paths.
    /// </summary>
    public async Task SaveProjectAsync(string path)
    {
        var project = BuildProject();
        var changeCount = _changeCount;

        await Task.Run(() => ProjectSerializer.Save(project, path)).ConfigureAwait(true);
        // An edit made while the file was being written is not in it, so it stays unsaved.
        if (changeCount == _changeCount) IsDirty = false;
        Status = $"Saved project with {project.Order.Quantity} cards to {Path.GetFileName(path)}.";
    }

    /// <summary>
    /// Snapshot of the working set as a project. Slots are cloned so a background write never
    /// observes an edit made after the snapshot.
    /// </summary>
    public MpcProject BuildProject()
    {
        var order = BuildCurrentOrder();
        for (var i = 0; i < order.Slots.Count; i++)
        {
            order.Slots[i] = order.Slots[i].Clone();
        }

        return new MpcProject
        {
            Order = order,
            SourceFilePaths = [.. LoadedFilePaths],
            EmptyExplicitGroups = _explicitGroups.Where(g => !Cards.Any(c => c.SourceFile == g)).ToList(),
        };
    }

    /// <summary>Opens a <c>.mpcproj</c>, replacing whatever is currently on screen.</summary>
    public async Task LoadProjectAsync(string path)
    {
        IsBusy = true;
        try
        {
            var project = await Task.Run(() => ProjectSerializer.Load(path)).ConfigureAwait(true);
            ApplyProject(project, isDirty: false);
            Status = $"Loaded project with {project.Order.Quantity} cards from {Path.GetFileName(path)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Restores the autosaved session, if any, replacing the (empty) startup working set. A
    /// session that cannot be read is reported to <paramref name="logFailure"/> and set aside.
    /// </summary>
    public async Task<RestoredSession?> RestoreSessionAsync(SessionStore store, Action<Exception> logFailure)
    {
        IsBusy = true;
        try
        {
            var session = await Task.Run(() => store.Load(logFailure)).ConfigureAwait(true);
            if (session is not null)
            {
                ApplyProject(session.Project, session.IsDirty);
                Status = $"Restored the last session with {session.Project.Order.Quantity} cards.";
            }

            return session;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyProject(MpcProject project, bool isDirty)
    {
        var order = project.Order;
        _applyingProject = true;
        try
        {
            CardbackId = order.CardbackId;
            CustomCardbackImagePath = order.CustomCardbackImagePath;
            CardbackName = order.CardbackName;
            CardbackQuery = order.CardbackQuery;
            Stock = order.Details.Stock;
            Foil = order.Details.Foil;

            // _explicitGroups must be populated before ReplaceCards, since replacing Cards
            // triggers RebuildGroups synchronously via CollectionChanged, and an empty explicit
            // group only survives that rebuild if it's already known.
            _explicitGroups.Clear();
            foreach (var group in project.EmptyExplicitGroups)
            {
                _explicitGroups.Add(group);
            }

            ReplaceCards(order.Slots);

            // Groups come from each slot's own SourceFile (restored by ProjectSerializer.Load
            // from its <groups> sidecar), not order.SourceFiles — Parse stamps that with just
            // the project's own file name, which is provenance only, not group membership.
            LoadedFiles.Clear();
            LoadedFiles.AddRange(order.Slots.Select(s => s.SourceFile).Distinct(StringComparer.Ordinal));
            LoadedFilePaths.Clear();
            LoadedFilePaths.AddRange(project.SourceFilePaths);
        }
        finally
        {
            _applyingProject = false;
        }

        IsDirty = isDirty;
        _ = ValidateAgainstApiAsync();
    }

    public void ExportTo(string path)
    {
        ThrowIfGlobalCardbackMissing();
        var order = BuildCurrentOrder();
        OrderXmlSerializer.Save(order, path, useCustomCardbackPlaceholderId: true);
        Status = $"Exported {order.Quantity} cards (bracket {BracketCalculator.ForQuantity(order.Quantity)}) to {Path.GetFileName(path)}.";
    }

    /// <summary>
    /// Writes the full package — order.xml plus a populated <c>cards/</c> folder — that the
    /// mpc-autofill desktop tool can be run against directly.
    /// </summary>
    public async Task<OrderPackageExporter.Result> ExportPackageAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            ThrowIfGlobalCardbackMissing();
            await RestoreCustomCardbackNameAsync(cancellationToken);
            var order = BuildCurrentOrder();
            var exporter = new OrderPackageExporter();

            var progress = new Progress<OrderPackageExporter.Progress>(p =>
                Status = p.Total == 0
                    ? "Preparing package…"
                    : $"Packaging images… {p.Completed}/{p.Total} — {p.CurrentItem}");

            var result = await exporter
                .ExportAsync(order, directory, progress, cancellationToken)
                .ConfigureAwait(true);

            Status = $"Exported {order.Quantity} cards to {Path.GetFileName(directory)} "
                     + $"({result.CustomImages} custom image(s) packaged"
                     + (result.HasFailures ? $", {result.FailedImages} failed" : string.Empty)
                     + ").";

            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RestoreCustomCardbackNameAsync(CancellationToken cancellationToken)
    {
        if (!HasCustomCardback || string.IsNullOrWhiteSpace(CardbackId)
            || (!string.IsNullOrWhiteSpace(CardbackName) && !string.Equals(CardbackName, CardbackId, StringComparison.Ordinal)))
        {
            return;
        }

        var info = await LookupCardInfoAsync(CardbackId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(info?.Name))
        {
            CardbackName = info.Name;
        }
    }

    public MpcOrder BuildCurrentOrder()
    {
        var order = new MpcOrder
        {
            CardbackId = CardbackId,
            CustomCardbackImagePath = CustomCardbackImagePath,
            CardbackName = CardbackName,
            CardbackQuery = CardbackQuery,
            Details = { Stock = Stock, Foil = Foil },
        };

        order.SourceFiles.AddRange(LoadedFiles);
        order.Slots.AddRange(Cards.Select(c => c.Slot));
        return order;
    }

    private void ReplaceCards(IEnumerable<CardSlot> slots)
    {
        foreach (var card in Cards)
        {
            card.CancelLoad();
        }

        Cards.Clear();

        foreach (var slot in slots)
        {
            Cards.Add(NewCard(slot));
        }
    }

    /// <summary>
    /// Rebuilds <see cref="DisplayedCards"/> from <see cref="Cards"/>. The quick-search text
    /// narrows the active card-view filter without changing its mode. When the custom-backs
    /// filter is on, matching cards are forced to show their back face so the grid actually
    /// renders the override image rather than the front.
    /// </summary>
    private void RefreshDisplayedCards()
    {
        DisplayedCards.Clear();

        IEnumerable<CardSlotViewModel> visibleCards;
        if (ShowOnlyInvalidCards)
        {
            visibleCards = Cards.Where(card => card.IsInvalid);
        }
        else if (ShowOnlyCustomBacks)
        {
            visibleCards = Cards.Where(card => card.HasCustomBack);
        }
        else
        {
            visibleCards = Cards;
        }

        var searchText = _appliedQuickSearchText.Trim();
        foreach (var card in visibleCards)
        {
            if (!MatchesQuickSearch(card, searchText))
            {
                continue;
            }

            card.ShowingBack = ShowOnlyCustomBacks;
            DisplayedCards.Add(card);
        }

        RebuildGroups();
    }

    /// <summary>
    /// Rebuilds <see cref="GroupedCards"/> from <see cref="DisplayedCards"/>. Existing
    /// <see cref="CardGroupViewModel"/> instances are reused by source file so
    /// <see cref="CardGroupViewModel.IsExpanded"/> is not reset every time the grid refreshes.
    /// </summary>
    private void RebuildGroups()
    {
        var groups = CardGrouping.GroupPreservingOrder(DisplayedCards, c => c.SourceFile);
        var availableGroups = groups.ToDictionary(group => group.Key, group => group.Items, StringComparer.Ordinal);
        foreach (var explicitKey in _explicitGroups)
        {
            availableGroups.TryAdd(explicitKey, []);
        }

        foreach (var key in availableGroups.Keys)
        {
            EnsureGroupIsOrdered(key);
        }

        var orderedGroups = _groupOrder
            .Where(availableGroups.ContainsKey)
            .Select(key => GetOrCreateGroupVm(key, availableGroups[key]))
            .ToList();

        // Do not clear and repopulate the bound collection. Besides creating unnecessary work,
        // that briefly removes every Expander from the visual tree whenever cards refresh. That
        // makes a header interaction look like its group disappeared, and can interrupt the
        // Expander's own expand/collapse transition. Keep the same group view-model instances
        // and reconcile their positions instead.
        for (var index = 0; index < orderedGroups.Count; index++)
        {
            var group = orderedGroups[index];
            if (index < GroupedCards.Count && ReferenceEquals(GroupedCards[index], group))
            {
                continue;
            }

            var currentIndex = GroupedCards.IndexOf(group);
            if (currentIndex >= 0)
            {
                GroupedCards.Move(currentIndex, index);
            }
            else
            {
                GroupedCards.Insert(index, group);
            }
        }

        while (GroupedCards.Count > orderedGroups.Count)
        {
            GroupedCards.RemoveAt(GroupedCards.Count - 1);
        }

        var activeKeys = orderedGroups.Select(group => group.SourceFile).ToHashSet(StringComparer.Ordinal);
        foreach (var staleKey in _groupsBySourceFile.Keys.Where(k => !activeKeys.Contains(k)).ToList())
        {
            _groupsBySourceFile.Remove(staleKey);
        }

        OnPropertyChanged(nameof(EmptyStateVisibility));
    }

    private CardGroupViewModel GetOrCreateGroupVm(string sourceFile, IReadOnlyList<CardSlotViewModel> items)
    {
        if (!_groupsBySourceFile.TryGetValue(sourceFile, out var groupVm))
        {
            groupVm = new CardGroupViewModel(sourceFile, CardLayout);
            _groupsBySourceFile[sourceFile] = groupVm;
        }

        groupVm.Cards.Clear();
        foreach (var card in items)
        {
            groupVm.Cards.Add(card);
        }

        return groupVm;
    }

    /// <summary>Persists the order chosen by the category ListView's built-in drag-and-drop.</summary>
    public void ReorderGroups(IEnumerable<CardGroupViewModel> orderedGroups)
    {
        _groupOrder.Clear();
        _groupOrder.AddRange(orderedGroups.Select(group => group.SourceFile).Distinct(StringComparer.Ordinal));
        ApplyGroupOrder();
        Status = "Reordered categories.";
    }

    /// <summary>Moves a dragged category immediately before the category it was dropped on.</summary>
    public void MoveGroup(string sourceFile, string targetSourceFile)
    {
        if (sourceFile == targetSourceFile)
        {
            return;
        }

        EnsureGroupIsOrdered(sourceFile);
        EnsureGroupIsOrdered(targetSourceFile);
        _groupOrder.Remove(sourceFile);
        _groupOrder.Insert(_groupOrder.IndexOf(targetSourceFile), sourceFile);
        ApplyGroupOrder();
        Status = "Reordered categories.";
    }

    private void ApplyGroupOrder()
    {
        foreach (var key in Cards.Select(card => card.SourceFile).Concat(_explicitGroups).Distinct(StringComparer.Ordinal))
        {
            EnsureGroupIsOrdered(key);
        }

        // Category order also needs to be reflected in the flat physical-slot list: that is the
        // canonical order exported to XML and used to reconstruct groups after reopening a project.
        var rankByGroup = _groupOrder.Select((group, rank) => (group, rank))
            .ToDictionary(pair => pair.group, pair => pair.rank, StringComparer.Ordinal);
        var desired = Cards.OrderBy(card => rankByGroup[card.SourceFile]).ToList();
        ApplyCardOrder(desired);

        RebuildGroups();
        MarkDirty();
    }

    /// <summary>
    /// Persists the order chosen by a category's GridView. When the custom-back filter is on,
    /// only its visible cards move; hidden cards retain their positions.
    /// </summary>
    public void ReorderCards(string sourceFile, IReadOnlyList<CardSlotViewModel> orderedCards)
    {
        var visibleCards = DisplayedCards.Where(card => card.SourceFile == sourceFile).ToList();
        if (visibleCards.Count != orderedCards.Count
            || !visibleCards.OrderBy(card => card.SlotIndex).SequenceEqual(orderedCards.OrderBy(card => card.SlotIndex)))
        {
            return;
        }

        var desired = Cards.ToList();
        var positions = desired.Select((card, index) => (card, index))
            .Where(pair => visibleCards.Contains(pair.card))
            .Select(pair => pair.index)
            .ToList();
        for (var i = 0; i < positions.Count; i++)
        {
            desired[positions[i]] = orderedCards[i];
        }

        ApplyCardOrder(desired);

        Reindex();
        Status = $"Reordered cards in \"{sourceFile}\".";
    }

    private void EnsureGroupIsOrdered(string sourceFile)
    {
        if (!_groupOrder.Contains(sourceFile, StringComparer.Ordinal))
        {
            _groupOrder.Add(sourceFile);
        }
    }

    /// <summary>Reorders <see cref="Cards"/> to <paramref name="desired"/>, inserting any card it doesn't hold yet.</summary>
    private void ApplyCardOrder(IReadOnlyList<CardSlotViewModel> desired)
    {
        for (var target = 0; target < desired.Count; target++)
        {
            var current = Cards.IndexOf(desired[target]);
            if (current < 0)
            {
                Cards.Insert(target, desired[target]);
            }
            else if (current != target)
            {
                Cards.Move(current, target);
            }
        }
    }

    partial void OnShowOnlyCustomBacksChanged(bool value)
    {
        if (value && ShowOnlyInvalidCards) ShowOnlyInvalidCards = false;
        RefreshDisplayedCards();
    }

    partial void OnShowOnlyInvalidCardsChanged(bool value)
    {
        if (value && ShowOnlyCustomBacks) ShowOnlyCustomBacks = false;
        RefreshDisplayedCards();
    }

    partial void OnQuickSearchTextChanged(string value)
    {
        // Rebuilding the groups starts their enter/exit animations. Wait for a brief pause in
        // typing so those animations cannot overlap for every character entered.
        _quickSearchDebounceTimer.Stop();
        _quickSearchDebounceTimer.Start();
    }

    private void OnQuickSearchDebounceTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        _appliedQuickSearchText = QuickSearchText;
        RefreshDisplayedCards();
    }

    private static bool MatchesQuickSearch(CardSlotViewModel card, string searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        var comparison = StringComparison.OrdinalIgnoreCase;
        return Contains(card.DisplayName) ||
               Contains(card.SourceFile) ||
               Contains(card.Slot.FrontId) ||
               Contains(card.Slot.FrontName) ||
               Contains(card.Slot.FrontQuery) ||
               Contains(card.Slot.BackId) ||
               Contains(card.Slot.BackName) ||
               Contains(card.Slot.BackQuery);

        bool Contains(string? value) => value?.Contains(searchText, comparison) == true;
    }

    private void Reindex()
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            Cards[i].UpdateIndex(i);
        }
    }

    private void PruneProvenance()
    {
        var activeGroups = Cards.Select(c => c.SourceFile).ToHashSet(StringComparer.Ordinal);
        for (var i = LoadedFiles.Count - 1; i >= 0; i--)
        {
            if (activeGroups.Contains(LoadedFiles[i])) continue;
            LoadedFiles.RemoveAt(i);
            if (i < LoadedFilePaths.Count) LoadedFilePaths.RemoveAt(i);
        }
    }
    partial void OnStockChanged(string value)
    {
        MarkDirty();
        OnPropertyChanged(nameof(SummaryText));
    }
    partial void OnFoilChanged(bool value) => MarkDirty();
    partial void OnCardbackIdChanged(string? value)
    {
        MarkDirty();
        OnPropertyChanged(nameof(HasCardback));
        unchecked { _validationVersion++; }
        _ = ValidateAgainstApiAsync();
    }
    partial void OnCustomCardbackImagePathChanged(string? value)
    {
        MarkDirty();
        OnPropertyChanged(nameof(HasCustomCardback));
        unchecked { _validationVersion++; }
        _ = ValidateAgainstApiAsync();
    }



    partial void OnMissingCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(MissingMessage));
        OnPropertyChanged(nameof(MissingVisibility));
    }

    partial void OnInvalidCardCountChanged(int value)
    {
        // Once validation no longer finds anything to review, its command button is hidden.
        // Leave the filtered view at the same time so the user is never left with an empty
        // grid and no visible way to restore the normal card list.
        if (value == 0 && ShowOnlyInvalidCards)
        {
            ShowOnlyInvalidCards = false;
        }

        OnPropertyChanged(nameof(HasInvalidCards));
        OnPropertyChanged(nameof(InvalidCardsVisibility));
    }

    partial void OnHasAppliedGlobalFiltersChanged(bool value)
    {
        OnPropertyChanged(nameof(HasInvalidCards));
        OnPropertyChanged(nameof(InvalidCardsVisibility));
    }

    partial void OnHasCardsChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanSaveProject));
    }

    partial void OnHasMissingGlobalCardbackChanged(bool value)
    {
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(MissingMessage));
        OnPropertyChanged(nameof(MissingVisibility));
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanSaveProject));
    }

    private void ThrowIfGlobalCardbackMissing()
    {
        if (HasMissingGlobalCardback)
            throw new InvalidOperationException("The global cardback is missing from mpcfill.com. Choose a replacement before exporting.");
    }

    public void Dispose()
    {
        _quickSearchDebounceTimer.Stop();
        _quickSearchDebounceTimer.Tick -= OnQuickSearchDebounceTimerTick;
        foreach (var card in _selectionObservedCards)
        {
            card.PropertyChanged -= OnCardPropertyChanged;
        }
        _selectionObservedCards.Clear();
        _validationCts?.Cancel();
        _validationCts?.Dispose();
        _imageCache.Dispose();
        _api.Dispose();
    }
}
