using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

/// <summary>One label/value line in the metadata table.</summary>
public sealed class CardDetailRow(string label, string value)
{
    public string Label => label;
    public string Value => value;
}

/// <summary>One Scryfall face's text, as the details template binds it.</summary>
public sealed class CardDetailFace(ScryfallFaceText face)
{
    public string Title => face.Title;
    public string TypeLine => face.TypeLine ?? string.Empty;
    public string OracleText => face.OracleText ?? string.Empty;
    public string Stats => face.Stats ?? string.Empty;
}

/// <summary>The card face shown on the dialog's left side, loaded at print resolution.</summary>
public sealed partial class CardDetailsImage : ObservableObject
{
    [ObservableProperty] public partial BitmapImage? Image { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial bool ImageFailed { get; set; }

    // Exposed as Visibility because x:Bind converters are unavailable in this template.
    public Visibility FailedVisibility => ImageFailed ? Visibility.Visible : Visibility.Collapsed;

    partial void OnImageFailedChanged(bool value) => OnPropertyChanged(nameof(FailedVisibility));
}

/// <summary>
/// Card face and metadata for whichever slot/side triggered the dialog — the front by default,
/// or the back when opened while the tile is flipped.
/// </summary>
public sealed partial class CardDetailsDialog : ContentDialog
{
    private readonly ImageCache _cache;
    private readonly string _imageId;
    private readonly string? _customImagePath;

    public CardDetailsDialog(MainViewModel viewModel, CardSlotViewModel card)
    {
        InitializeComponent();

        _cache = viewModel.ImageCache;
        _imageId = card.CurrentImageId;
        _customImagePath = card.ShowingBack
            ? card.Slot.CustomBackImagePath
            : card.Slot.CustomFrontImagePath;

        CardTitle = card.DisplayName;
        Rows = BuildRows(viewModel, card);

        Loaded += async (_, _) => await LoadImageAsync();
        Loaded += async (_, _) => await LoadScryfallAsync(viewModel, card);
    }

    public string CardTitle { get; }

    public List<CardDetailRow> Rows { get; }

    public CardDetailsImage Face { get; } = new();

    private static List<CardDetailRow> BuildRows(MainViewModel viewModel, CardSlotViewModel card)
    {
        var rows = new List<CardDetailRow>();
        // A placeholder-free front (ADR 0002) has no Drive id, so no MPC metadata either.
        var driveFace = card.ShowingBack || card.Slot.HasFrontDriveId;
        var info = driveFace ? viewModel.GetCardInfo(card.CurrentImageId) : null;

        if (!string.IsNullOrWhiteSpace(info?.SourceName))
        {
            rows.Add(new CardDetailRow("Source Name", info.SourceName));
        }

        rows.Add(new CardDetailRow(
            "Source Type",
            (!card.ShowingBack && card.Slot.HasCustomFrontImage) || (card.ShowingBack && card.Slot.HasCustomBackImage)
                ? "Local File" : "Google Drive"));

        if (!string.IsNullOrWhiteSpace(info?.CardType))
        {
            rows.Add(new CardDetailRow("Class", info.CardType));
        }

        if (driveFace)
        {
            rows.Add(new CardDetailRow("Identifier", card.CurrentImageId));
        }

        if (!string.IsNullOrWhiteSpace(info?.Language))
        {
            rows.Add(new CardDetailRow("Language", info.Language));
        }

        if (info?.Dpi is { } dpi)
        {
            rows.Add(new CardDetailRow("Resolution", $"{dpi} DPI"));
        }

        if (info?.Size is { } size)
        {
            rows.Add(new CardDetailRow("File Size", FormatFileSize(size)));
        }

        if (!string.IsNullOrWhiteSpace(info?.SearchQ))
        {
            rows.Add(new CardDetailRow("Search Query", info.SearchQ));
        }

        rows.Add(new CardDetailRow("Slot", card.SlotLabel));
        rows.Add(new CardDetailRow("Source File", card.SourceFile));

        return rows;
    }

    private static string FormatFileSize(long bytes)
    {
        double mb = bytes / 1024.0 / 1024.0;
        return mb >= 0.1 ? $"{mb:0.##} MB" : $"{bytes / 1024.0:0.##} KB";
    }

    /// <summary>
    /// Shows the card's Scryfall printing. An unbound card is matched by fuzzy name and the match
    /// saved as its binding (which marks the project dirty); any failure leaves the section hidden.
    /// </summary>
    private async Task LoadScryfallAsync(MainViewModel viewModel, CardSlotViewModel card)
    {
        ScryfallCard? printing;
        try
        {
            if (card.Slot.ScryfallId is { } id)
            {
                printing = await viewModel.Scryfall.GetCardAsync(id);
            }
            else
            {
                var name = ScryfallClient.LookupName(card.Slot.FrontName);
                printing = name.Length == 0 ? null : await viewModel.Scryfall.GetNamedFuzzyAsync(name);
                if (printing is not null && Guid.TryParse(printing.Id, out var matched))
                {
                    card.SetScryfallBinding(matched.ToString("D"));
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ArgumentException)
        {
            return;
        }

        if (printing is null)
        {
            return;
        }

        if (Uri.TryCreate(printing.FrontImageUris?.Normal, UriKind.Absolute, out var image))
        {
            ScryfallImage.Source = new BitmapImage(image);
            ScryfallImage.Visibility = Visibility.Visible;
        }

        ScryfallFaces.ItemsSource = ScryfallCardText.Faces(printing).Select(face => new CardDetailFace(face)).ToList();
        var rows = new List<CardDetailRow>();
        if (!string.IsNullOrWhiteSpace(printing.SetName))
        {
            rows.Add(new CardDetailRow("Set", $"{printing.SetName} ({printing.Set?.ToUpperInvariant()})"));
        }
        if (!string.IsNullOrWhiteSpace(printing.CollectorNumber))
        {
            rows.Add(new CardDetailRow("Collector Number", printing.CollectorNumber));
        }
        if (ScryfallCardText.Rarity(printing) is { } rarity)
        {
            rows.Add(new CardDetailRow("Rarity", rarity));
        }
        if (!string.IsNullOrWhiteSpace(printing.Artist))
        {
            rows.Add(new CardDetailRow("Artist", printing.Artist));
        }
        ScryfallRows.ItemsSource = rows;

        if (Uri.TryCreate(printing.ScryfallUri, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps)
        {
            ScryfallLink.NavigateUri = page;
        }
        else
        {
            ScryfallLink.Visibility = Visibility.Collapsed;
        }

        ScryfallSection.Visibility = Visibility.Visible;
    }

    private async Task LoadImageAsync()
    {
        // A custom front is already on disk — show it directly, same as the grid tile does.
        if (_customImagePath is not null)
        {
            if (File.Exists(_customImagePath))
            {
                Face.Image = new BitmapImage { UriSource = new Uri(_customImagePath) };
            }
            else
            {
                Face.ImageFailed = true;
            }

            Face.IsLoading = false;
            return;
        }

        // Print resolution, not the grid's 400px thumbnail — this dialog is meant to be looked at closely.
        var path = await _cache.GetFullImageAsync(_imageId);

        if (path is null)
        {
            Face.ImageFailed = true;
            Face.IsLoading = false;
            return;
        }

        Face.Image = new BitmapImage { UriSource = new Uri(path) };
        Face.IsLoading = false;
    }
}
