using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using Windows.Storage.Pickers;

namespace MpcOrderManager.Views;

/// <summary>
/// Browses mpcfill.com's full cardback catalogue and lets the user pick a group back or the
/// app-wide default card back. There is no search box — the cardbacks endpoint has no query
/// parameter, it always returns the full catalogue.
///
/// Also doubles as the required placeholder picker for a custom local back image: "Use a local
/// file instead…" switches the dialog into local-file mode, where the same catalogue grid below
/// is repurposed to choose which card back the local file "pretends to be" rather than to pick a
/// Drive image directly — mirroring <see cref="ImageSearchDialog"/>'s equivalent front-image flow.
/// </summary>
public sealed partial class CardbackSearchDialog : ContentDialog
{
    // Cell size a tile actually occupies in the GridView (196x273.5 tile + 4px margin per side,
    // rounded up to whole layout pixels).
    private const double CellWidth = 204;
    private const double CellHeight = 282;
    private const int MinColumns = 3;
    private const int MinRows = 2;
    private const double MaximumDialogHeight = 1400;

    private readonly MainViewModel _viewModel;
    private readonly ImageCache _cache;
    private readonly nint _hwnd;

    private readonly ImagePickerController _picker;

    private readonly Notifier _state = new();

    public CardbackSearchDialog(MainViewModel viewModel, nint hwnd)
    {
        InitializeComponent();
        PickerGridConfirm.Attach(ResultsGrid, () => GetTemplateChild("PrimaryButton") as Button);

        _viewModel = viewModel;
        _cache = viewModel.ImageCache;
        _hwnd = hwnd;

        _state.IsLoading = true;
        _state.StatusText = "Loading card backs…";
        _state.EmptyResultsVisibility = Visibility.Collapsed;
        _picker = new ImagePickerController(_cache, ResultTiles, () =>
        {
            SelectedId = null;
            IsPrimaryButtonEnabled = false;
        });

        Loaded += async (_, _) =>
        {
            SizeGridAreaToWindow();

            if (XamlRoot is not null)
            {
                XamlRoot.Changed += OnXamlRootChanged;
            }

            await LoadCardbacksAsync();
        };

        Unloaded += (_, _) =>
        {
            _picker.Dispose();
            if (XamlRoot is not null)
            {
                XamlRoot.Changed -= OnXamlRootChanged;
            }
        };
    }

    /// <summary>The local file path picked via "Use a local file instead…", or null in the ordinary Drive-picker flow.</summary>
    public string? PendingCustomImagePath { get; private set; }

    // Set while ImageCropControl is standing in for the catalogue grid (between "Use a local file
    // instead…" and the crop being accepted), so OnPrimaryButtonClick knows to apply the crop
    // instead of treating the click as "use selected back".
    private string? _pendingCropSourcePath;
    private string? _pendingCropDestinationPath;

    private async void OnUseLocalFileClicked(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in (string[])[".png", ".jpg", ".jpeg", ".webp", ".bmp"])
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        _pendingCropSourcePath = file.Path;
        _pendingCropDestinationPath = CustomImagePaths.NewCroppedFilePath();

        PrimaryButtonText = "Use this crop";
        IsPrimaryButtonEnabled = true;
        _state.IsCropping = true;
        await CropControl.LoadAsync(file.Path);
    }

    /// <summary>
    /// Applies the pending crop and enters local-file (placeholder-pick) mode. Called from
    /// OnPrimaryButtonClick while IsCropping is true, instead of nesting a second ContentDialog —
    /// WinUI 3 only allows one ContentDialog open at a time, and this dialog is already open.
    /// </summary>
    private bool TryApplyPendingCrop()
    {
        if (_pendingCropSourcePath is null || _pendingCropDestinationPath is null)
        {
            return false;
        }

        if (!CropControl.ApplyCrop(_pendingCropDestinationPath))
        {
            // ApplyCrop already set CropControl.State.StatusText with the error; stay in
            // cropping mode so the user sees it and can retry or pick a different file.
            return false;
        }

        PendingCustomImagePath = _pendingCropDestinationPath;
        _pendingCropSourcePath = null;
        _pendingCropDestinationPath = null;

        _state.IsCropping = false;
        PrimaryButtonText = "Use as placeholder";
        // No placeholder is chosen yet at this point (the catalogue grid, nothing selected) —
        // re-disable until OnSelectionChanged picks a result, mirroring the plain catalogue-browse
        // flow's own IsPrimaryButtonEnabled="False" starting state.
        IsPrimaryButtonEnabled = SelectedId is not null;
        _state.StatusText = "Pick the card back this local image should pretend to be.";
        _state.IsInLocalFileMode = true;
        return true;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_state.IsCropping)
        {
            // Applying the crop is synchronous (ImageCropper.ApplyCrop) and just re-enters
            // local-file mode on success — the dialog should stay open either way, so always
            // cancel this click and let the user press the (now re-labeled) Primary button again.
            args.Cancel = true;
            TryApplyPendingCrop();
        }
    }

    // XamlRoot.Changed fires for the app window's actual resize, not for our own dialog-content
    // layout changes, so it can't re-trigger itself off the result list growing.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeGridAreaToWindow();

    /// <summary>
    /// Sizes GridArea from the available window size alone — never from GridArea's own content.
    /// Falls back to a minimum 3x2 grid when the window is very small (e.g. a constrained/low-res
    /// display), rather than overflowing it.
    /// </summary>
    private void SizeGridAreaToWindow()
    {
        var available = XamlRoot?.Size ?? default;
        if (available.Width <= 0 || available.Height <= 0)
        {
            return;
        }

        var dialogWidth = Math.Max(MinColumns * CellWidth + 64, Math.Min(1600, available.Width * 0.9));
        // Leave the picker close to the available window height. The previous 85% cap left the
        // result grid just short of its last row, producing an otherwise-useless tiny scrollbar.
        var dialogHeight = Math.Max(MinRows * CellHeight + 160, Math.Min(MaximumDialogHeight, available.Height * 0.95));

        Resources["ContentDialogMaxWidth"] = dialogWidth;
        Resources["ContentDialogMaxHeight"] = dialogHeight;

        var gridWidth = dialogWidth - 64;
        var gridHeight = dialogHeight - 160;

        var columns = Math.Max(MinColumns, (int)(gridWidth / CellWidth));
        var rows = Math.Max(MinRows, (int)(gridHeight / CellHeight));

        GridArea.Width = columns * CellWidth;
        GridArea.Height = rows * CellHeight;
    }

    /// <summary>The dialog's mutable display state, bound via x:Bind against this object's properties.</summary>
    public Notifier State => _state;

    public string? SelectedId { get; private set; }

    public ObservableCollection<PickerTile> ResultTiles { get; } = [];

    private async Task LoadCardbacksAsync()
    {
        _state.IsLoading = true;
        try
        {
            var ids = await _viewModel.GetCardbacksAsync().ConfigureAwait(true);

            if (ids.Count == 0)
            {
                _state.StatusText = "No card backs available.";
                _state.EmptyResultsVisibility = Visibility.Visible;
            }

            _picker.SetResults(ids);
        }
        catch (Exception)
        {
            _state.StatusText = "Could not load card backs. Check your connection and try again.";
            _state.EmptyResultsVisibility = Visibility.Visible;
        }
        finally
        {
            _state.IsLoading = false;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var tile in e.RemovedItems.OfType<PickerTile>())
        {
            tile.IsSelected = false;
        }

        var selected = ResultsGrid.SelectedItem as PickerTile;
        foreach (var tile in e.AddedItems.OfType<PickerTile>())
        {
            tile.IsSelected = true;
        }

        SelectedId = selected?.DriveId;
        IsPrimaryButtonEnabled = SelectedId is not null;
    }

    private void OnResultsContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is PickerTile tile) _picker.EnsureLoaded(tile);
    }

    /// <summary>
    /// Plain-property notifier for the dialog's display state. Deliberately avoids the
    /// [ObservableProperty] source generator — this project's CommunityToolkit.Mvvm generator
    /// has proven unreliable on classes with several partial properties added in one session,
    /// so these use hand-rolled SetProperty instead, same base type, no generation involved.
    /// </summary>
    public sealed class Notifier : ObservableObject
    {
        private bool _isLoading;
        private string _statusText = string.Empty;
        private Visibility _emptyResultsVisibility;
        private bool _isInLocalFileMode;
        private bool _isCropping;

        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

        /// <summary>
        /// True while ImageCropControl is standing in for the catalogue grid, between "Use a
        /// local file instead…" and the crop being accepted or cancelled. Drives
        /// CatalogueAreaVisibility/CropAreaVisibility together so exactly one of the two is shown.
        /// </summary>
        public bool IsCropping
        {
            get => _isCropping;
            set
            {
                if (SetProperty(ref _isCropping, value))
                {
                    OnPropertyChanged(nameof(CatalogueAreaVisibility));
                    OnPropertyChanged(nameof(CropAreaVisibility));
                }
            }
        }

        public Visibility CatalogueAreaVisibility => IsCropping ? Visibility.Collapsed : Visibility.Visible;
        public Visibility CropAreaVisibility => IsCropping ? Visibility.Visible : Visibility.Collapsed;

        public bool IsInLocalFileMode
        {
            get => _isInLocalFileMode;
            set => SetProperty(ref _isInLocalFileMode, value);
        }

        public Visibility EmptyResultsVisibility
        {
            get => _emptyResultsVisibility;
            set => SetProperty(ref _emptyResultsVisibility, value);
        }
    }
}
