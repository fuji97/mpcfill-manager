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
            _state.MinimumZoom = ImageCropper.MinimumScale(info.Width, info.Height);
            _state.CenterX = ImageCropper.DefaultRegion.CenterX;
            _state.CenterY = ImageCropper.DefaultRegion.CenterY;
            _state.Zoom = ImageCropper.DefaultRegion.Scale;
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
                new CropRegion(_state.CenterX, _state.CenterY, _state.Zoom));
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
        var coverScale = Math.Max(FrameWidth / _sourceSize.Width, FrameHeight / _sourceSize.Height);
        var renderedWidth = _sourceSize.Width * coverScale;
        var renderedHeight = _sourceSize.Height * coverScale;
        var pointX = (FrameWidth - renderedWidth) / 2 + _state.CenterX * renderedWidth;
        var pointY = (FrameHeight - renderedHeight) / 2 + _state.CenterY * renderedHeight;

        // CompositeTransform scales around the frame center and then translates. Multiplying the
        // centering delta by Zoom keeps the chosen source point under the frame center.
        _state.DisplayTranslateX = (FrameCenterX - pointX) * _state.Zoom;
        _state.DisplayTranslateY = (FrameCenterY - pointY) * _state.Zoom;
        _state.ZoomLabel = $"{_state.Zoom * 100:0}%";
        _state.IsAddingBleed = _state.Zoom < 0.999;
    }

    private void ClampCenter()
    {
        var (baseWidth, baseHeight) = LargestAspectRect(_sourceSize.Width, _sourceSize.Height);
        var windowWidth = baseWidth / _state.Zoom;
        var windowHeight = baseHeight / _state.Zoom;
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

    private void OnZoomChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) =>
        UpdateDisplay();

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint((UIElement)sender).Properties.MouseWheelDelta;
        _state.Zoom = Math.Clamp(_state.Zoom + (delta > 0 ? 0.1 : -0.1),
            _state.MinimumZoom, ZoomSlider.Maximum);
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
        var displayScale = coverScale * _state.Zoom;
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
        _state.Zoom = 1;
        UpdateDisplay();
    }

    private void OnFitClicked(object sender, RoutedEventArgs e)
    {
        _state.CenterX = 0.5;
        _state.CenterY = 0.5;
        _state.Zoom = _state.MinimumZoom;
        UpdateDisplay();
    }

    public sealed class Notifier : ObservableObject
    {
        private bool _isLoading;
        private bool _isAddingBleed;
        private string _statusText = string.Empty;
        private string _zoomLabel = "100%";
        private double _centerX = 0.5;
        private double _centerY = 0.5;
        private double _zoom = 1;
        private double _minimumZoom = 0.1;
        private double _displayTranslateX;
        private double _displayTranslateY;

        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
        public bool IsAddingBleed { get => _isAddingBleed; set => SetProperty(ref _isAddingBleed, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
        public string ZoomLabel { get => _zoomLabel; set => SetProperty(ref _zoomLabel, value); }
        public double CenterX { get => _centerX; set => SetProperty(ref _centerX, value); }
        public double CenterY { get => _centerY; set => SetProperty(ref _centerY, value); }
        public double Zoom { get => _zoom; set => SetProperty(ref _zoom, value); }
        public double MinimumZoom { get => _minimumZoom; set => SetProperty(ref _minimumZoom, value); }
        public double DisplayTranslateX { get => _displayTranslateX; set => SetProperty(ref _displayTranslateX, value); }
        public double DisplayTranslateY { get => _displayTranslateY; set => SetProperty(ref _displayTranslateY, value); }
    }
}
