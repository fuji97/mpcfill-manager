using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

/// <summary>One card back shown in the preview dialog.</summary>
public sealed partial class CardbackPreview : ObservableObject
{
    [ObservableProperty] public partial BitmapImage? Image { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial bool ImageFailed { get; set; }

    public CardbackPreview(string cardbackId, string title, string usageLabel, string? customImagePath = null)
    {
        CardbackId = cardbackId;
        Title = title;
        UsageLabel = usageLabel;
        CustomImagePath = customImagePath;
    }

    public string CardbackId { get; }

    public string Title { get; }

    public string UsageLabel { get; }

    /// <summary>Absolute path to a local file, or null when this back is Drive-hosted.</summary>
    public string? CustomImagePath { get; }

    // Exposed as Visibility because x:Bind converters are unavailable in this template.
    public Visibility FailedVisibility => ImageFailed ? Visibility.Visible : Visibility.Collapsed;

    partial void OnImageFailedChanged(bool value) => OnPropertyChanged(nameof(FailedVisibility));
}

/// <summary>Shows the app-wide default card back and offers a replacement picker.</summary>
public sealed partial class CardbackPreviewDialog : ContentDialog
{
    private readonly ImageCache _cache;

    public CardbackPreviewDialog(MainViewModel viewModel)
    {
        InitializeComponent();

        // Reuse the grid's cache so an already-downloaded back appears immediately.
        _cache = viewModel.ImageCache;
        Backs = BuildBacks(viewModel);
        Summary = Backs.Count == 0
            ? "No default card back is set. Every new group starts with the default card back; choose one from the mpcfill.com catalogue."
            : "Every new group starts with this card back. Changing it never changes existing groups unless you choose to apply it.";

        Loaded += async (_, _) => await LoadPreviewsAsync(DispatcherQueue);
    }

    public List<CardbackPreview> Backs { get; }

    public string Summary { get; }

    private static List<CardbackPreview> BuildBacks(MainViewModel viewModel)
    {
        var backs = new List<CardbackPreview>();

        var back = viewModel.DefaultCardBack;
        if (!back.IsEmpty)
        {
            var groups = viewModel.GroupsUsing(back).Count;
            backs.Add(new CardbackPreview(
                back.Id ?? string.Empty,
                string.IsNullOrWhiteSpace(back.Name) ? "Default card back" : back.Name,
                $"Used by {groups} group(s) in this project",
                back.CustomImagePath));
        }

        return backs;
    }

    private async Task LoadPreviewsAsync(DispatcherQueue dispatcher)
    {
        foreach (var back in Backs)
        {
            // A custom local back is already on disk — read it directly, no cache or network
            // involved, mirroring CardSlotViewModel.LoadImageAsync's custom-front branch.
            if (back.CustomImagePath is { } customPath)
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (File.Exists(customPath))
                    {
                        var bitmap = new BitmapImage { DecodePixelWidth = 400 };
                        bitmap.UriSource = new Uri(customPath);
                        back.Image = bitmap;
                    }
                    else
                    {
                        back.ImageFailed = true;
                    }

                    back.IsLoading = false;
                });
                continue;
            }

            var path = await _cache.GetThumbnailAsync(back.CardbackId);

            dispatcher.TryEnqueue(() =>
            {
                if (path is null)
                {
                    back.ImageFailed = true;
                }
                else
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = 400 };
                    bitmap.UriSource = new Uri(path);
                    back.Image = bitmap;
                }

                back.IsLoading = false;
            });
        }
    }
}
