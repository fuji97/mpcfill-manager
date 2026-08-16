using Microsoft.UI.Xaml.Controls;

namespace MpcOrderManager.Views;

/// <summary>
/// Thin standalone-dialog wrapper around <see cref="ImageCropControl"/>, for entry points that
/// crop a file *before* any other <c>ContentDialog</c> is open (currently only
/// <c>MainWindow.OnSetCustomImage</c>). <see cref="ImageSearchDialog"/>/
/// <see cref="CardbackSearchDialog"/> embed <see cref="ImageCropControl"/> directly into their own
/// content instead of using this wrapper, since they are themselves already an open
/// <c>ContentDialog</c> at the point cropping starts — WinUI 3 only allows one open at a time, and
/// showing this dialog on top of one of those would throw and crash an unpackaged app (no global
/// unhandled-exception handler here).
/// </summary>
public sealed partial class ImageCropDialog : ContentDialog
{
    private readonly string _destinationPath;

    public ImageCropDialog(string sourcePath, string destinationPath)
    {
        InitializeComponent();

        _destinationPath = destinationPath;

        Loaded += (_, _) => _ = CropControl.LoadAsync(sourcePath);
    }

    /// <summary>Path to the newly-written cropped file, set only after the Primary button is used.</summary>
    public string? CroppedImagePath { get; private set; }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!CropControl.ApplyCrop(_destinationPath))
        {
            args.Cancel = true;
            return;
        }

        CroppedImagePath = _destinationPath;
    }
}
