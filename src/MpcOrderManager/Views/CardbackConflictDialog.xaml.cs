using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>One selectable card back, with a preview and the files that use it.</summary>
public sealed partial class CardbackChoice : ObservableObject
{
    [ObservableProperty] public partial BitmapImage? Image { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;

    public CardbackChoice(CardbackOption option)
    {
        Option = option;
        FilesLabel = string.Join(", ", option.UsedByFiles);
    }

    public CardbackOption Option { get; }

    public string CardbackId => Option.CardbackId;

    public string FilesLabel { get; }
}

public sealed partial class CardbackConflictDialog : ContentDialog
{
    private readonly ImageCache _cache = new();

    public CardbackConflictDialog(IReadOnlyList<CardbackOption> options)
    {
        InitializeComponent();
        Closed += (_, _) => _cache.Dispose();

        Options = options.Select(o => new CardbackChoice(o)).ToList();
        SelectedCardback = Options.FirstOrDefault()?.Option;

        Loaded += async (_, _) =>
        {
            // Preselect the first option so the primary button is always meaningful.
            if (OptionsGrid.Items.Count > 0)
            {
                OptionsGrid.SelectedIndex = 0;
            }

            await LoadPreviewsAsync(DispatcherQueue);
        };
    }

    public List<CardbackChoice> Options { get; }

    public CardbackOption? SelectedCardback { get; private set; }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OptionsGrid.SelectedItem is CardbackChoice choice)
        {
            SelectedCardback = choice.Option;
        }

        IsPrimaryButtonEnabled = OptionsGrid.SelectedItem is not null;
    }

    private async Task LoadPreviewsAsync(DispatcherQueue dispatcher)
    {
        foreach (var option in Options)
        {
            var path = await _cache.GetThumbnailAsync(option.CardbackId);

            dispatcher.TryEnqueue(() =>
            {
                if (path is not null)
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = 300 };
                    bitmap.UriSource = new Uri(path);
                    option.Image = bitmap;
                }

                option.IsLoading = false;
            });
        }
    }
}
