using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace MpcOrderManager.Views;

/// <summary>
/// Debug/dev tool: browse mpcfill.com search results and interactively tune the ScaleX/ScaleY
/// bleed-crop values applied to card tile images across the app, instead of guessing values and
/// rebuilding to check each time. Not linked from the main UI in a way normal users would find
/// it, but not hidden behind a build flag either — cheap to keep around for the next time source
/// scans need re-tuning.
/// </summary>
public sealed partial class CropCalibrationDialog : ContentDialog
{
    private readonly MainViewModel _viewModel;
    private readonly ImageCache _cache;
    private CancellationTokenSource? _loadCts;

    private readonly Notifier _state = new();

    public CropCalibrationDialog(MainViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _cache = viewModel.ImageCache;

        _state.StatusText = "Search for a card, pick a result, then drag the sliders.";
        _state.ScaleX = 1.0;
        _state.ScaleY = 1.0;
        _state.LinkAxes = true;
        UpdateLabels();
    }

    public Notifier State => _state;

    private void OnQueryBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            _ = RunSearchAsync();
        }
    }

    private void OnSearchClicked(object sender, RoutedEventArgs e) => _ = RunSearchAsync();

    private async Task RunSearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        _state.StatusText = "Searching…";
        ResultsPanel.Children.Clear();

        try
        {
            var ids = await _viewModel.SearchImagesAsync(query).ConfigureAwait(true);
            ResultsPanel.Children.Clear();

            if (ids.Count == 0)
            {
                _state.StatusText = $"No results for \"{query}\".";
                return;
            }

            _state.StatusText = $"{ids.Count} results — click one to preview.";

            foreach (var id in ids.Take(30))
            {
                var thumb = new Image
                {
                    Width = 60,
                    Height = 84,
                    Stretch = Stretch.UniformToFill,
                    Margin = new Thickness(2),
                };
                thumb.Tapped += (_, _) => _ = LoadPreviewAsync(id);
                ResultsPanel.Children.Add(thumb);

                _ = LoadResultThumbnailAsync(id, thumb);
            }
        }
        catch (Exception)
        {
            _state.StatusText = "Search failed. Check your connection and try again.";
        }
    }

    private async Task LoadResultThumbnailAsync(string driveId, Image target)
    {
        var path = await _cache.GetThumbnailAsync(driveId).ConfigureAwait(true);
        if (path is not null)
        {
            target.Source = new BitmapImage { DecodePixelWidth = 120, UriSource = new Uri(path) };
        }
    }

    private async Task LoadPreviewAsync(string driveId)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        _state.IsLoading = true;
        try
        {
            var path = await _cache.GetThumbnailAsync(driveId, token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            PreviewImage.Source = path is not null
                ? new BitmapImage { DecodePixelWidth = 300, UriSource = new Uri(path) }
                : null;

            _state.StatusText = path is not null
                ? $"Previewing {driveId}."
                : "Could not load that image.";
        }
        finally
        {
            _state.IsLoading = false;
        }
    }

    private void OnScaleXChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_state.LinkAxes)
        {
            // Move Y by the same delta as X when linked. A ratio-preserving approach (matching
            // the current Y/X asymmetry) breaks at the 1.0 baseline — e.g. right after Reset,
            // where (ScaleY - 1.0) is exactly 0, permanently pinning Y at 1.0 no matter how X
            // moves — so use a plain delta instead.
            _state.ScaleY += e.NewValue - e.OldValue;
        }

        UpdateLabels();
    }

    private void OnScaleYChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        UpdateLabels();
    }

    private void OnResetClicked(object sender, RoutedEventArgs e)
    {
        _state.ScaleX = 1.0;
        _state.ScaleY = 1.0;
        UpdateLabels();
    }

    private void OnCopySnippetClicked(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText($"ScaleX=\"{_state.ScaleX:0.####}\" ScaleY=\"{_state.ScaleY:0.####}\"");
        Clipboard.SetContent(package);
        _state.StatusText = "Copied ScaleX/ScaleY attribute text to the clipboard.";
    }

    private void UpdateLabels()
    {
        _state.ScaleXLabel = $"ScaleX: {_state.ScaleX:0.####}";
        _state.ScaleYLabel = $"ScaleY: {_state.ScaleY:0.####}";
        _state.SnippetText = $"<ScaleTransform ScaleX=\"{_state.ScaleX:0.####}\" ScaleY=\"{_state.ScaleY:0.####}\" />";
    }

    /// <summary>
    /// Plain-property notifier for the dialog's display state. Deliberately avoids the
    /// [ObservableProperty] source generator — this project's CommunityToolkit.Mvvm generator
    /// has proven unreliable on classes with several partial properties added in one session,
    /// so these use hand-rolled SetProperty instead, same base type, no generation involved.
    /// </summary>
    public sealed class Notifier : ObservableObject
    {
        private double _scaleX = 1.0;
        private double _scaleY = 1.0;
        private bool _isLoading;
        private bool _linkAxes = true;
        private string _statusText = string.Empty;
        private string _scaleXLabel = string.Empty;
        private string _scaleYLabel = string.Empty;
        private string _snippetText = string.Empty;

        public double ScaleX { get => _scaleX; set => SetProperty(ref _scaleX, value); }
        public double ScaleY { get => _scaleY; set => SetProperty(ref _scaleY, value); }
        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
        public bool LinkAxes { get => _linkAxes; set => SetProperty(ref _linkAxes, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
        public string ScaleXLabel { get => _scaleXLabel; set => SetProperty(ref _scaleXLabel, value); }
        public string ScaleYLabel { get => _scaleYLabel; set => SetProperty(ref _scaleYLabel, value); }
        public string SnippetText { get => _snippetText; set => SetProperty(ref _snippetText, value); }
    }
}
