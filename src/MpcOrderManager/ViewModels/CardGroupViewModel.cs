using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

namespace MpcOrderManager.ViewModels;

/// <summary>
/// One collapsible section of the card grid — every <see cref="CardSlotViewModel"/> that shares
/// a source XML file. Reused by <see cref="MainViewModel"/> across refreshes (keyed by
/// <see cref="SourceFile"/>) so <see cref="IsExpanded"/> survives deletes, filter toggles, and
/// loading more files.
/// </summary>
public sealed partial class CardGroupViewModel : ObservableObject
{
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;
    [ObservableProperty] public partial BitmapImage? BackImage { get; set; }

    public CardGroupViewModel(string sourceFile, CardLayoutViewModel layout)
    {
        SourceFile = sourceFile;
        Layout = layout;
        Cards.CollectionChanged += OnCardsChanged;
    }

    [ObservableProperty] public partial string SourceFile { get; set; } = string.Empty;

    /// <summary>Shared group width, so the group template can bind it without a converter.</summary>
    public CardLayoutViewModel Layout { get; }

    public ObservableCollection<CardSlotViewModel> Cards { get; private set; } = [];

    /// <summary>Replaces the group's cards with one Reset instead of a change per card; no-op when unchanged.</summary>
    public void SetCards(IReadOnlyList<CardSlotViewModel> items)
    {
        if (Cards.SequenceEqual(items)) return;
        Cards.CollectionChanged -= OnCardsChanged;
        Cards = new ObservableCollection<CardSlotViewModel>(items);
        Cards.CollectionChanged += OnCardsChanged;
        OnPropertyChanged(nameof(Cards));
        OnPropertyChanged(nameof(CountText));
    }

    public string CountText => IsImporting ? "Importing…" : $"{Cards.Count} card{(Cards.Count == 1 ? "" : "s")}";

    /// <summary>True while the group's cards are being imported: the header is disabled and shows a spinner.</summary>
    [ObservableProperty] public partial bool IsImporting { get; set; }

    public bool IsIdle => !IsImporting;

    // Exposed as Visibility because x:Bind converters are unavailable in the header template.
    public Visibility ImportingVisibility => IsImporting ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IdleVisibility => IsImporting ? Visibility.Collapsed : Visibility.Visible;

    partial void OnIsImportingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(ImportingVisibility));
        OnPropertyChanged(nameof(IdleVisibility));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>The group back shown by the header's back button.</summary>
    public CardBack Back { get; private set; } = CardBack.None;

    /// <summary>Whether the back is the app-wide default; the header icon is accent-coloured when not.</summary>
    public bool IsDefaultBack { get; private set; }

    // Exposed as Visibility because x:Bind converters are unavailable in the header template.
    public Visibility DefaultBackIconVisibility => IsDefaultBack ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CustomBackIconVisibility => IsDefaultBack ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BackImageVisibility => BackImage is null ? Visibility.Collapsed : Visibility.Visible;

    partial void OnBackImageChanged(BitmapImage? value) => OnPropertyChanged(nameof(BackImageVisibility));

    public string BackTooltip => Back.IsEmpty
        ? "No card back: choose this group's back"
        : $"Group card back: {(string.IsNullOrWhiteSpace(Back.Name) ? Back.Id ?? Path.GetFileName(Back.CustomImagePath) : Back.Name)}{(IsDefaultBack ? " (default card back)" : "")}. Click to change";

    /// <summary>Shows <paramref name="back"/>, reloading the thumbnail only when the image changed.</summary>
    public async void SetBack(CardBack back, bool isDefault, ImageCache cache)
    {
        if (isDefault != IsDefaultBack)
        {
            IsDefaultBack = isDefault;
            OnPropertyChanged(nameof(DefaultBackIconVisibility));
            OnPropertyChanged(nameof(CustomBackIconVisibility));
            OnPropertyChanged(nameof(BackTooltip));
        }

        if (back == Back) return;

        var imageChanged = !back.IsSameAs(Back);
        Back = back;
        OnPropertyChanged(nameof(BackTooltip));
        if (!imageChanged) return;

        BackImage = null;
        try
        {
            var path = back.HasCustomImage ? back.CustomImagePath
                : back.IsEmpty ? null
                : await cache.GetThumbnailAsync(back.Id!);
            // A newer back may have been set while the thumbnail downloaded.
            if (path is null || !File.Exists(path) || !ReferenceEquals(Back, back)) return;

            BackImage = new BitmapImage { DecodePixelWidth = 240, UriSource = new Uri(path) };
        }
        catch (Exception)
        {
            // The thumbnail is decoration; the button still works without it.
        }
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(CountText));
}
