using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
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

    public string SourceFile { get; }

    /// <summary>Shared group width, so the group template can bind it without a converter.</summary>
    public CardLayoutViewModel Layout { get; }

    public ObservableCollection<CardSlotViewModel> Cards { get; } = [];

    public string CountText => $"{Cards.Count} card{(Cards.Count == 1 ? "" : "s")}";

    /// <summary>The group back shown by the header's back button.</summary>
    public CardBack Back { get; private set; } = CardBack.None;

    public string BackTooltip => Back.IsEmpty
        ? "No card back: choose this group's back"
        : $"Group card back: {(string.IsNullOrWhiteSpace(Back.Name) ? Back.Id ?? Path.GetFileName(Back.CustomImagePath) : Back.Name)}. Click to change";

    /// <summary>Shows <paramref name="back"/>, reloading the thumbnail only when the image changed.</summary>
    public async void SetBack(CardBack back, ImageCache cache)
    {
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

            BackImage = new BitmapImage { DecodePixelWidth = 64, UriSource = new Uri(path) };
        }
        catch (Exception)
        {
            // The thumbnail is decoration; the button still works without it.
        }
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(CountText));
}
