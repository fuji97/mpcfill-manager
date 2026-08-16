using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using Windows.Foundation;
using ImageSharpImage = SixLabors.ImageSharp.Image;

namespace MpcOrderManager.Views;

/// <summary>
/// Card-print framing surface for local images. The fixed outer frame is the complete print area;
/// the inset guide marks the approximate trim. Scale 1 fills the print area with the source's
/// existing bleed. The user can zoom out to the whole-image endpoint, where export extends the
/// nearest edge pixels into any uncovered print area.
/// </summary>
public sealed partial class ImageCropControl : UserControl
{
    private const double FrameWidth = 315;
    private const double FrameHeight = 440;
    private const double FrameCenterX = FrameWidth / 2;
    private const double FrameCenterY = FrameHeight / 2;

    private readonly Notifier _state = new();
    private string? _sourcePath;
    private Size _sourceSize;
    private bool _isDragging;
    private Point _dragStart;
    private double _centerXAtDragStart;
    private double _centerYAtDragStart;

    public ImageCropControl() => InitializeComponent();

    public Notifier State => _state;

    public async Task LoadAsync(string sourcePath)
    {
        _sourcePath = sourcePath;
        _state.IsLoading = true;
        _state.StatusText = "Loading image…";

        try
        {
            var info = await ImageSharpImage.IdentifyAsync(sourcePath).ConfigureAwait(true);
            _sourceSize = new Size(info.Width, info.Height);
            var minimumZoom = ImageCropper.MinimumScale(info.Width, info.Height);
            var wholeImageScale = 100 / minimumZoom;

            // Whole-image fit only reaches the source edges. Add a visible 10% print margin so
            // the action really generates bleed on every constrained edge, and keep
            // another useful range beyond it for manual framing. Even an already-card-shaped
            // source therefore has a slider that extends well past 100%.
            _state.FitWithBleedScale = wholeImageScale * 1.10;
            _state.MaximumScale = Math.Max(150, _state.FitWithBleedScale * 1.25);
            _state.CenterX = ImageCropper.DefaultRegion.CenterX;
            _state.CenterY = ImageCropper.DefaultRegion.CenterY;
            _state.Scale = 100;
            PreviewImage.Source = new BitmapImage(new Uri(sourcePath));
            _state.StatusText = $"{info.Width} × {info.Height} px · drag or scroll to adjust";
            UpdateDisplay();
        }
        catch (Exception)
        {
            _state.StatusText = "Could not load that image.";
        }
        finally
        {
            _state.IsLoading = false;
        }
    }

    public bool ApplyCrop(string destinationPath)
    {
        if (_sourcePath is null)
        {
            return false;
        }

        try
        {
            ImageCropper.ApplyCrop(_sourcePath, destinationPath,
                new CropRegion(_state.CenterX, _state.CenterY, ScaleToZoom(_state.Scale)));
            return true;
        }
        catch (Exception)
        {
            _state.StatusText = "Could not create the cropped image. Try a different file.";
            return false;
        }
    }

    private void UpdateDisplay()
    {
        if (_sourceSize.Width <= 0 || _sourceSize.Height <= 0)
        {
            return;
        }

        ClampCenter();
        var zoom = ScaleToZoom(_state.Scale);
        var coverScale = Math.Max(FrameWidth / _sourceSize.Width, FrameHeight / _sourceSize.Height);
        var renderedWidth = _sourceSize.Width * coverScale;
        var renderedHeight = _sourceSize.Height * coverScale;
        var pointX = (FrameWidth - renderedWidth) / 2 + _state.CenterX * renderedWidth;
        var pointY = (FrameHeight - renderedHeight) / 2 + _state.CenterY * renderedHeight;

        // CompositeTransform scales around the frame center and then translates. Multiplying the
        // centering delta by Zoom keeps the chosen source point under the frame center.
        _state.DisplayZoom = zoom;
        _state.DisplayTranslateX = (FrameCenterX - pointX) * zoom;
        _state.DisplayTranslateY = (FrameCenterY - pointY) * zoom;
        _state.ScaleLabel = $"{_state.Scale:0}%";
        _state.IsAddingBleed = _state.Scale > 100.5;
    }

    private void ClampCenter()
    {
        var (baseWidth, baseHeight) = LargestAspectRect(_sourceSize.Width, _sourceSize.Height);
        var zoom = ScaleToZoom(_state.Scale);
        var windowWidth = baseWidth / zoom;
        var windowHeight = baseHeight / zoom;
        _state.CenterX = ClampCenterAxis(_state.CenterX, windowWidth, _sourceSize.Width);
        _state.CenterY = ClampCenterAxis(_state.CenterY, windowHeight, _sourceSize.Height);
    }

    private static double ClampCenterAxis(double normalizedCenter, double windowSize, double imageSize)
    {
        if (windowSize >= imageSize)
        {
            return 0.5;
        }

        var half = windowSize / imageSize / 2;
        return Math.Clamp(normalizedCenter, half, 1 - half);
    }

    private static (double Width, double Height) LargestAspectRect(double width, double height)
    {
        var widthIfFullHeight = height * ImageCropper.AspectRatio;
        return widthIfFullHeight <= width
            ? (widthIfFullHeight, height)
            : (width, width / ImageCropper.AspectRatio);
    }

    private static double ScaleToZoom(double scale) => 100 / Math.Max(scale, 1);

    private void OnScaleChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) =>
        UpdateDisplay();

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint((UIElement)sender).Properties.MouseWheelDelta;
        _state.Scale = Math.Clamp(_state.Scale + (delta > 0 ? -5 : 5),
            ScaleSlider.Minimum, _state.MaximumScale);
        UpdateDisplay();
        e.Handled = true;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = true;
        _dragStart = e.GetCurrentPoint((UIElement)sender).Position;
        _centerXAtDragStart = _state.CenterX;
        _centerYAtDragStart = _state.CenterY;
        ((UIElement)sender).CapturePointer(e.Pointer);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || _sourceSize.Width <= 0 || _sourceSize.Height <= 0)
        {
            return;
        }

        var position = e.GetCurrentPoint((UIElement)sender).Position;
        var coverScale = Math.Max(FrameWidth / _sourceSize.Width, FrameHeight / _sourceSize.Height);
        var displayScale = coverScale * ScaleToZoom(_state.Scale);
        _state.CenterX = _centerXAtDragStart - (position.X - _dragStart.X) / displayScale / _sourceSize.Width;
        _state.CenterY = _centerYAtDragStart - (position.Y - _dragStart.Y) / displayScale / _sourceSize.Height;
        UpdateDisplay();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            ((UIElement)sender).ReleasePointerCaptures();
        }
    }

    private void OnResetClicked(object sender, RoutedEventArgs e)
    {
        _state.CenterX = 0.5;
        _state.CenterY = 0.5;
        _state.Scale = 100;
        UpdateDisplay();
    }

    private void OnFitClicked(object sender, RoutedEventArgs e)
    {
        _state.CenterX = 0.5;
        _state.CenterY = 0.5;
        _state.Scale = _state.FitWithBleedScale;
        UpdateDisplay();
    }

    public sealed class Notifier : ObservableObject
    {
        private bool _isLoading;
        private bool _isAddingBleed;
        private string _statusText = string.Empty;
        private string _scaleLabel = "100%";
        private double _centerX = 0.5;
        private double _centerY = 0.5;
        private double _scale = 100;
        private double _maximumScale = 100;
        private double _fitWithBleedScale = 110;
        private double _displayZoom = 1;
        private double _displayTranslateX;
        private double _displayTranslateY;

        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
        public bool IsAddingBleed { get => _isAddingBleed; set => SetProperty(ref _isAddingBleed, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
        public string ScaleLabel { get => _scaleLabel; set => SetProperty(ref _scaleLabel, value); }
        public double CenterX { get => _centerX; set => SetProperty(ref _centerX, value); }
        public double CenterY { get => _centerY; set => SetProperty(ref _centerY, value); }
        public double Scale { get => _scale; set => SetProperty(ref _scale, value); }
        public double MaximumScale { get => _maximumScale; set => SetProperty(ref _maximumScale, value); }
        public double FitWithBleedScale { get => _fitWithBleedScale; set => SetProperty(ref _fitWithBleedScale, value); }
        public double DisplayZoom { get => _displayZoom; set => SetProperty(ref _displayZoom, value); }
        public double DisplayTranslateX { get => _displayTranslateX; set => SetProperty(ref _displayTranslateX, value); }
        public double DisplayTranslateY { get => _displayTranslateY; set => SetProperty(ref _displayTranslateY, value); }
    }
}
