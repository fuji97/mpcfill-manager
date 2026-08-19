using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager.ViewModels;

/// <summary>
/// One tile in the grid. Images load lazily — the bitmap is only fetched when the tile
/// is realised by the virtualising panel, which keeps an 800-card order responsive.
/// </summary>
public sealed partial class CardSlotViewModel : ObservableObject
{
    private readonly ImageCache _cache;
    private readonly DispatcherQueue _dispatcher;

    // Partial properties (not fields) so the CsWinRT generators emit correct WinRT marshalling.
    [ObservableProperty] public partial bool ShowingBack { get; set; }
    [ObservableProperty] public partial BitmapImage? Image { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool ImageFailed { get; set; }
    [ObservableProperty] public partial string DisplayName { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsMissingFromApi { get; set; }
    [ObservableProperty] public partial bool IsBackMissingFromApi { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string? FrontInvalidReason { get; set; }
    [ObservableProperty] public partial string? BackInvalidReason { get; set; }

    private CancellationTokenSource? _loadCts;

    public CardSlotViewModel(CardSlot slot, int slotIndex, ImageCache cache, DispatcherQueue dispatcher)
    {
        Slot = slot;
        SlotIndex = slotIndex;
        _cache = cache;
        _dispatcher = dispatcher;
        DisplayName = PrettyName(slot.FrontName);
    }

    public CardSlot Slot { get; }

    public int SlotIndex { get; private set; }

    public bool HasCustomBack => Slot.HasCustomBack;

    /// <summary>The flip button only exists on tiles that actually have a second face.</summary>
    public Visibility FlipVisibility => Slot.HasCustomBack ? Visibility.Visible : Visibility.Collapsed;

    public string FlipTooltip => ShowingBack ? "Show front" : "Show back";

    public string SourceFile => Slot.SourceFile;

    // Visibility is exposed directly because x:Bind converters are unavailable in a
    // DataTemplate whose lookup root is a Window rather than a FrameworkElement.
    public Visibility FailedVisibility => ImageFailed ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MissingVisibility => IsMissingFromApi || IsBackMissingFromApi ? Visibility.Visible : Visibility.Collapsed;

    public bool IsInvalid => !string.IsNullOrWhiteSpace(FrontInvalidReason) || !string.IsNullOrWhiteSpace(BackInvalidReason);

    public Visibility WarningVisibility => IsInvalid || IsMissingFromApi || IsBackMissingFromApi
        ? Visibility.Visible : Visibility.Collapsed;

    public string WarningTooltip => IsInvalid
        ? string.Join("\n", new[] { FrontInvalidReason, BackInvalidReason }.Where(reason => !string.IsNullOrWhiteSpace(reason)))
        : IsMissingFromApi && IsBackMissingFromApi ? "Front and per-card back are not recognised by mpcfill.com."
        : IsMissingFromApi ? "Front is not recognised by mpcfill.com."
        : "Per-card back is not recognised by mpcfill.com.";

    /// <summary>Slot numbers shown to the user are 1-based; the XML itself is 0-based.</summary>
    public string SlotLabel => $"#{SlotIndex + 1}";

    public string CurrentImageId => ShowingBack && Slot.BackId is not null ? Slot.BackId : Slot.FrontId;

    public bool HasCustomImage => Slot.HasCustomFrontImage;

    /// <summary>Badge marking tiles whose front was replaced by a user-supplied file.</summary>
    public Visibility CustomImageVisibility =>
        Slot.HasCustomFrontImage && !ShowingBack ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Highlight ring shown around a tile that is part of the current selection.</summary>
    public Visibility SelectionVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Clears this slot's custom front image, reverting to whatever placeholder id/name/query it
    /// already had — clearing is a revert, not a new placeholder choice, so no placeholder
    /// parameter is needed here. To set a custom image, see
    /// <see cref="SetCustomImageWithPlaceholder"/>, which requires one.
    /// </summary>
    public void SetCustomImage(string? path)
    {
        Slot.CustomFrontImagePath = path;
        DisplayName = PrettyName(
            path is not null && !ShowingBack ? Path.GetFileName(path) : Slot.FrontName);

        OnPropertyChanged(nameof(HasCustomImage));
        OnPropertyChanged(nameof(CustomImageVisibility));

        // Force a reload so the tile shows the new source immediately.
        Image = null;
        ImageFailed = false;
        _ = LoadImageAsync();
    }

    /// <summary>
    /// Points this slot's front at a file on disk, together with the placeholder identity it
    /// "pretends to be" — the id/name/query shown elsewhere in the app (search metadata, the
    /// exported file name, what the slot reverts to if the custom image is later cleared). The
    /// placeholder is required every time a custom image is attached, rather than silently
    /// inheriting whatever front the slot had before, so two different custom images never end
    /// up sharing a stale or accidental identity. Export copies the file into the package rather
    /// than downloading <see cref="CardSlot.FrontId"/>.
    /// </summary>
    public void SetCustomImageWithPlaceholder(string path, string placeholderId, string? placeholderName, string? placeholderQuery)
    {
        Slot.ApplyCustomImage(path, placeholderId, placeholderName, placeholderQuery);
        DisplayName = PrettyName(!ShowingBack ? Path.GetFileName(path) : Slot.BackName);

        OnPropertyChanged(nameof(HasCustomImage));
        OnPropertyChanged(nameof(CustomImageVisibility));
        OnPropertyChanged(nameof(CurrentImageId));

        Image = null;
        ImageFailed = false;
        _ = LoadImageAsync();
    }

    /// <summary>
    /// Points this slot's front at a Drive-hosted image picked from the mpcfill.com catalogue.
    /// Clears any local custom image, since a picked Drive image must take priority — otherwise
    /// <see cref="LoadImageAsync"/>'s custom-image guard would keep showing the old file.
    /// </summary>
    public void SetFrontImageId(string driveId, string? name, string? query)
    {
        Slot.FrontId = driveId;
        Slot.FrontName = name ?? Slot.FrontName;
        Slot.FrontQuery = query;
        Slot.CustomFrontImagePath = null;

        DisplayName = PrettyName(!ShowingBack ? Slot.FrontName : Slot.BackName);

        OnPropertyChanged(nameof(HasCustomImage));
        OnPropertyChanged(nameof(CustomImageVisibility));
        OnPropertyChanged(nameof(CurrentImageId));

        Image = null;
        ImageFailed = false;
        _ = LoadImageAsync();
    }

    /// <summary>
    /// Points this slot's per-card back override at a Drive-hosted image picked from the
    /// mpcfill.com catalogue. A slot with no prior override gains one, which also makes the
    /// flip button appear.
    /// </summary>
    public void SetBackImageId(string driveId, string? name, string? query)
    {
        Slot.BackId = driveId;
        Slot.BackName = name ?? Slot.BackName;
        Slot.BackQuery = query;

        DisplayName = PrettyName(ShowingBack ? Slot.BackName : Slot.FrontName);

        OnPropertyChanged(nameof(HasCustomBack));
        OnPropertyChanged(nameof(FlipVisibility));
        OnPropertyChanged(nameof(CurrentImageId));

        if (ShowingBack)
        {
            Image = null;
            ImageFailed = false;
            _ = LoadImageAsync();
        }
    }

    public void UpdateIndex(int index)
    {
        SlotIndex = index;
        OnPropertyChanged(nameof(SlotIndex));
        OnPropertyChanged(nameof(SlotLabel));
    }

    partial void OnImageFailedChanged(bool value) => OnPropertyChanged(nameof(FailedVisibility));

    partial void OnIsMissingFromApiChanged(bool value) { OnPropertyChanged(nameof(MissingVisibility)); OnPropertyChanged(nameof(WarningVisibility)); OnPropertyChanged(nameof(WarningTooltip)); }

    partial void OnIsBackMissingFromApiChanged(bool value) { OnPropertyChanged(nameof(MissingVisibility)); OnPropertyChanged(nameof(WarningVisibility)); OnPropertyChanged(nameof(WarningTooltip)); }

    partial void OnFrontInvalidReasonChanged(string? value) => NotifyInvalidChanged();

    partial void OnBackInvalidReasonChanged(string? value) => NotifyInvalidChanged();

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectionVisibility));

    private void NotifyInvalidChanged()
    {
        OnPropertyChanged(nameof(IsInvalid));
        OnPropertyChanged(nameof(WarningVisibility));
        OnPropertyChanged(nameof(WarningTooltip));
    }

    partial void OnShowingBackChanged(bool value)
    {
        DisplayName = PrettyName(value && Slot.BackName is not null ? Slot.BackName : Slot.FrontName);
        OnPropertyChanged(nameof(CurrentImageId));
        OnPropertyChanged(nameof(FlipTooltip));
        Image = null;
        _ = LoadImageAsync();
    }

    /// <summary>Toggles the visible face. No-op on single-faced cards.</summary>
    [RelayCommand]
    private void Flip()
    {
        if (Slot.HasCustomBack)
        {
            ShowingBack = !ShowingBack;
        }
    }

    /// <summary>Fetches the current face's thumbnail; safe to call repeatedly.</summary>
    public async Task LoadImageAsync()
    {
        if (Image is not null || IsLoading)
        {
            return;
        }

        // A custom front is already on disk — show it directly, no cache or network involved.
        if (!ShowingBack && Slot.HasCustomFrontImage)
        {
            var custom = Slot.CustomFrontImagePath!;
            if (File.Exists(custom))
            {
                var bitmap = new BitmapImage { DecodePixelWidth = 300 };
                bitmap.UriSource = new Uri(custom);
                Image = bitmap;
                ImageFailed = false;
            }
            else
            {
                // The user moved or deleted the file after choosing it.
                ImageFailed = true;
            }

            IsLoading = false;
            return;
        }

        var id = CurrentImageId;
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        IsLoading = true;
        ImageFailed = false;

        try
        {
            var path = await _cache.GetThumbnailAsync(id, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                _dispatcher.TryEnqueue(() =>
                {
                    // Only this load's own flag — a newer load for the same tile (e.g. after
                    // flipping) may already be in flight and must not be clobbered back to false.
                    if (!token.IsCancellationRequested || _loadCts?.Token != token)
                    {
                        return;
                    }

                    IsLoading = false;
                });
                return;
            }

            // Bitmaps must be created on the UI thread.
            _dispatcher.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || id != CurrentImageId)
                {
                    // A cancelled/stale load must still release IsLoading unless a newer load
                    // for this tile has already taken over (otherwise the tile gets stuck
                    // showing a spinner forever — see the guard at the top of this method).
                    if (_loadCts?.Token == token)
                    {
                        IsLoading = false;
                    }

                    return;
                }

                if (path is null)
                {
                    ImageFailed = true;
                }
                else
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = 300 };
                    bitmap.UriSource = new Uri(path);
                    Image = bitmap;
                }

                IsLoading = false;
            });
        }
        catch (OperationCanceledException)
        {
            // Tile scrolled out of view before the download finished. Only clear IsLoading if
            // no newer load has since started for this tile.
            if (_loadCts?.Token == token)
            {
                IsLoading = false;
            }
        }
        catch (Exception)
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (_loadCts?.Token == token)
                {
                    ImageFailed = true;
                    IsLoading = false;
                }
            });
        }
    }

    public void CancelLoad() => _loadCts?.Cancel();

    /// <summary>Turns "Mana Vault (Borderless Mark Tedin).jpg" into a readable label.</summary>
    private static string PrettyName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "(unnamed)";
        }

        var name = raw.Trim();
        foreach (var ext in (string[])[".png", ".jpg", ".jpeg", ".webp"])
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^ext.Length];
            }
        }

        return name;
    }
}
