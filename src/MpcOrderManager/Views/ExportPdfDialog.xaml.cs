using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MpcOrderManager.Views;

/// <summary>Type-driven PDF settings with a rendered preview of the first output page.</summary>
public sealed partial class ExportPdfDialog : ContentDialog
{
    private readonly MpcOrder _order;
    private readonly IAutofillImageSource _imageSource;
    private CancellationTokenSource? _previewCancellation;
    private bool _isLoaded;
    private int _previewVersion;

    public ExportPdfDialog(MpcOrder order, IAutofillImageSource imageSource)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(imageSource);
        _order = order;
        _imageSource = imageSource;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public PrintPdfOptions Options => BuildOptions();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        UpdateSettingsPanels();
        UpdateBackControls();
        QueuePreview();
    }

    private void OnExportTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NormalSettingsPanel is null) return;
        UpdateSettingsPanels();
        QueuePreview();
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e) => QueuePreview();

    private void OnBacksChanged(object sender, SelectionChangedEventArgs e)
    {
        // Controls declared later in the XAML may still be unassigned during InitializeComponent.
        if (NormalUpsideDownBox is null || SilhouetteReverseBackOrderBox is null) return;
        UpdateBackControls();
        QueuePreview();
    }

    private void UpdateBackControls()
    {
        UpdateBackControls(NormalBacksBox, NormalBackLayoutBox, NormalUpsideDownBox, NormalReverseBackOrderBox);
        UpdateBackControls(SilhouetteBacksBox, SilhouetteBackLayoutBox, SilhouetteUpsideDownBox, SilhouetteReverseBackOrderBox);

        static void UpdateBackControls(ComboBox backs, ComboBox layout, CheckBox upsideDown, CheckBox reverse)
        {
            var placement = (PdfBackPlacement)Math.Max(0, backs.SelectedIndex);
            var hasBacks = placement != PdfBackPlacement.None ? Visibility.Visible : Visibility.Collapsed;
            layout.Visibility = hasBacks;
            upsideDown.Visibility = hasBacks;
            reverse.Visibility = placement == PdfBackPlacement.AtEnd ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateSettingsPanels()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        NormalSettingsPanel.Visibility = silhouette ? Visibility.Collapsed : Visibility.Visible;
        SilhouetteSettingsPanel.Visibility = silhouette ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QueuePreview()
    {
        if (!_isLoaded) return;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var version = ++_previewVersion;
        _ = UpdatePreviewAsync(version, _previewCancellation.Token);
    }

    private async Task UpdatePreviewAsync(int version, CancellationToken token)
    {
        PreviewLoadingPanel.Visibility = Visibility.Visible;
        PreviewProgress.IsActive = true;
        PreviewError.IsOpen = false;
        PreviewImage.Source = null;
        string? temporaryPath = null;

        try
        {
            await Task.Delay(180, token);
            var options = BuildOptions();
            var layout = PdfExporter.GetLayout(options);
            var previewOrder = BuildPreviewOrder(layout.CardsPerSheet);
            temporaryPath = Path.Combine(Path.GetTempPath(), $"mpc-pdf-preview-{Guid.NewGuid():N}.pdf");
            await new PdfExporter().ExportAsync(previewOrder, temporaryPath, options, _imageSource,
                cancellationToken: token);

            var file = await StorageFile.GetFileFromPathAsync(temporaryPath);
            var document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            using var page = document.GetPage(0);
            using var stream = new InMemoryRandomAccessStream();
            var renderOptions = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 900 };
            await page.RenderToStreamAsync(stream, renderOptions);
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            token.ThrowIfCancellationRequested();
            if (version != _previewVersion) return;

            PreviewImage.Source = bitmap;
            var typeLabel = options.Type == PdfExportType.Silhouette ? "Silhouette" : "Normal";
            PreviewSummary.Text = $"{typeLabel} PDF · {layout.CardsPerSheet} cards per sheet · "
                + $"{layout.PageWidthMm:0.#} × {layout.PageHeightMm:0.#} mm"
                + options.Backs switch
                {
                    PdfBackPlacement.Alternated => " · backs alternated",
                    PdfBackPlacement.AtEnd => " · backs at the end",
                    _ => " · fronts only",
                }
                + (options.IncludeBacks && options.BackLayout == PdfBackLayout.Linear ? " · linear backs" : "");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (version != _previewVersion) return;
            PreviewError.Message = ex.Message;
            PreviewError.IsOpen = true;
            PreviewSummary.Text = "Change a setting to retry the preview.";
        }
        finally
        {
            if (version == _previewVersion)
            {
                PreviewProgress.IsActive = false;
                PreviewLoadingPanel.Visibility = Visibility.Collapsed;
            }

            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private PrintPdfOptions BuildOptions()
    {
        var silhouette = ExportTypeBox.SelectedIndex == 1;
        var backs = (PdfBackPlacement)Math.Max(0, (silhouette ? SilhouetteBacksBox : NormalBacksBox).SelectedIndex);
        return new PrintPdfOptions(
            silhouette ? PdfExportType.Silhouette : PdfExportType.Normal,
            (silhouette ? SilhouettePaperBox.SelectedIndex : NormalPaperBox.SelectedIndex) == 1
                ? SilhouettePaperSize.Letter
                : SilhouettePaperSize.A4,
            RegistrationBox.SelectedIndex == 1
                ? SilhouetteRegistrationMarks.Four
                : SilhouetteRegistrationMarks.Three,
            backs,
            (silhouette ? SilhouetteUpsideDownBox : NormalUpsideDownBox).IsChecked == true,
            (silhouette ? SilhouetteReverseBackOrderBox : NormalReverseBackOrderBox).IsChecked == true,
            (silhouette ? SilhouetteBackLayoutBox : NormalBackLayoutBox).SelectedIndex == 1
                ? PdfBackLayout.Linear
                : PdfBackLayout.Mirrored);
    }

    private MpcOrder BuildPreviewOrder(int cardsPerSheet) => new()
    {
        CardbackId = _order.CardbackId,
        CardbackName = _order.CardbackName,
        CardbackQuery = _order.CardbackQuery,
        CustomCardbackImagePath = _order.CustomCardbackImagePath,
        Slots = _order.Slots.Take(cardsPerSheet).Select(slot => slot.Clone()).ToList(),
    };

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _isLoaded = false;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
    }
}
