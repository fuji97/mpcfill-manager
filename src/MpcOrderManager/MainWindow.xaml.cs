using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using MpcOrderManager.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace MpcOrderManager;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainViewModel(DispatcherQueue);
        Title = "MPC Order Manager";
    }

    public MainViewModel ViewModel { get; }

    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private async void OnOpenFiles(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".xml");

        // Required in WinUI 3 desktop: pickers are COM objects that need an owner window.
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0)
        {
            return;
        }

        await ViewModel.LoadFilesAsync(
            files.Select(f => f.Path).ToList(),
            ResolveCardbackConflictAsync);
    }

    /// <summary>
    /// Accepts the drag only when it carries at least one .xml file, so dropping anything
    /// else shows the "no" cursor rather than silently doing nothing.
    /// </summary>
    private async void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        // Inspecting the items is async, so the deferral keeps the event alive until we answer.
        var deferral = e.GetDeferral();
        try
        {
            var hasXml = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Any(IsXml);

            e.AcceptedOperation = hasXml ? DataPackageOperation.Copy : DataPackageOperation.None;
            if (hasXml)
            {
                e.DragUIOverride.Caption = "Load order XML";
                e.DragUIOverride.IsGlyphVisible = true;
                DropOverlay.Visibility = Visibility.Visible;
            }
        }
        catch (Exception)
        {
            // A drag source that fails to hand over its items is not something to report.
            e.AcceptedOperation = DataPackageOperation.None;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;

        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        List<string> paths;
        try
        {
            paths = (await e.DataView.GetStorageItemsAsync())
                .OfType<StorageFile>()
                .Where(IsXml)
                .Select(f => f.Path)
                .ToList();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Could not read the dropped files", ex.Message);
            return;
        }
        finally
        {
            deferral.Complete();
        }

        if (paths.Count == 0)
        {
            ViewModel.Status = "Only .xml order files can be dropped.";
            return;
        }

        await ViewModel.LoadFilesAsync(paths, ResolveCardbackConflictAsync);
    }

    private static bool IsXml(StorageFile file) =>
        string.Equals(file.FileType, ".xml", StringComparison.OrdinalIgnoreCase);

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        // Exporting more than MPC accepts produces a file that cannot be submitted — say so first.
        if (ViewModel.IsOversize)
        {
            var warn = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Order is too large for one MPC project",
                Content = ViewModel.OversizeMessage + "\n\nExport anyway?",
                PrimaryButtonText = "Export anyway",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await warn.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "merged-order",
        };
        picker.FileTypeChoices.Add("MPC Autofill order", [".xml"]);

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            ViewModel.ExportTo(file.Path);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Export failed", ex.Message);
        }
    }

    /// <summary>
    /// Exports order.xml together with a populated cards/ folder, so the result can be handed
    /// straight to the mpc-autofill desktop tool with no downloading step.
    /// </summary>
    private async void OnExportPackage(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        if (ViewModel.IsOversize)
        {
            var warn = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Order is too large for one MPC project",
                Content = ViewModel.OversizeMessage + "\n\nExport anyway?",
                PrimaryButtonText = "Export anyway",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await warn.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return;
        }

        try
        {
            var result = await ViewModel.ExportPackageAsync(folder.Path);

            var message =
                $"Wrote {OrderPackageExporter.OrderFileName} and {result.DownloadedImages + result.CustomImages} "
                + $"image(s) to:\n{result.Directory}\n\n"
                + "Run the mpc-autofill desktop tool from this folder — it will pick up the images "
                + "without downloading them again.";

            if (result.HasFailures)
            {
                message += $"\n\n{result.FailedImages} image(s) could not be retrieved "
                           + "(dead Drive links, or a custom file that has since moved). "
                           + "The tool will try to download those itself.";
            }

            await ShowMessageAsync("Package exported", message);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Export failed", ex.Message);
        }
    }

    private async void OnViewCardback(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCardback)
        {
            ViewModel.Status = "No card back is set — open an order XML that specifies one.";
            return;
        }

        var dialog = new CardbackPreviewDialog(ViewModel) { XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// Opens the tile's own flyout at the cursor. Selecting the card first means a subsequent
    /// Delete acts on what the user right-clicked rather than on a stale selection elsewhere.
    /// </summary>
    private void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CardSlotViewModel card } element)
        {
            return;
        }

        // Preserve an existing multi-selection that includes this card, so "Delete" can act on
        // the whole group; otherwise reduce the selection to just the right-clicked tile.
        if (!CardGrid.SelectedItems.Contains(card))
        {
            CardGrid.SelectedItems.Clear();
            CardGrid.SelectedItems.Add(card);
        }

        if (FlyoutBase.GetAttachedFlyout(element) is not MenuFlyout flyout)
        {
            return;
        }

        // "Remove custom image" would be dead weight on a card that has no custom image, so it
        // is hidden rather than shown disabled. Located by name because the flyout lives in a
        // DataTemplate, where x:Bind cannot reach a converter (the lookup root is a Window).
        foreach (var item in flyout.Items)
        {
            if (item is MenuFlyoutItem { Name: "RemoveCustomImageItem" } removeItem)
            {
                removeItem.Visibility = card.HasCustomImage ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // ShowAttachedFlyout has no positional overload, so show it explicitly at the pointer.
        flyout.ShowAt(element, new FlyoutShowOptions
        {
            Position = e.GetPosition(element),
            ShowMode = FlyoutShowMode.Standard,
        });

        e.Handled = true;
    }

    /// <summary>The view model behind the tile whose context-menu item was clicked.</summary>
    private static CardSlotViewModel? CardFor(object sender) =>
        (sender as FrameworkElement)?.DataContext as CardSlotViewModel;

    /// <summary>Opens the card details dialog for the tapped tile.</summary>
    private async void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        var dialog = new CardDetailsDialog(ViewModel, card) { XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
    }

    private async void OnSetCustomImage(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in (string[])[".png", ".jpg", ".jpeg", ".webp", ".bmp"])
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        card.SetCustomImage(file.Path);
        ViewModel.Status = $"Slot {card.SlotLabel} now uses {Path.GetFileName(file.Path)}.";
    }

    private void OnClearCustomImage(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        if (!card.HasCustomImage)
        {
            ViewModel.Status = "That card is not using a custom image.";
            return;
        }

        card.SetCustomImage(null);
        ViewModel.Status = $"Slot {card.SlotLabel} restored to its original image.";
    }

    /// <summary>
    /// Deletes the right-clicked card, or the whole selection when it is part of one.
    /// </summary>
    private void OnDeleteCard(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        var selected = CardGrid.SelectedItems.OfType<CardSlotViewModel>().ToList();
        ViewModel.RemoveCards(selected.Contains(card) ? selected : [card]);
    }

    private void OnRemoveSelected(object sender, RoutedEventArgs e)
    {
        var selected = CardGrid.SelectedItems.OfType<CardSlotViewModel>().ToList();
        if (selected.Count == 0)
        {
            ViewModel.Status = "Select one or more cards first (Ctrl/Shift-click for multiple).";
            return;
        }

        ViewModel.RemoveCards(selected);
    }

    private async void OnClearAll(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Clear all cards?",
            Content = $"This removes all {ViewModel.Quantity} cards from the current order.",
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.RemoveCards(ViewModel.Cards.ToList());
            ViewModel.LoadedFiles.Clear();
        }
    }

    /// <summary>
    /// Kicks off the image fetch only once a tile is actually realised, so opening a large
    /// order does not queue hundreds of downloads for cards that are never scrolled to.
    /// </summary>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is CardSlotViewModel recycled)
            {
                recycled.CancelLoad();
            }

            return;
        }

        if (args.Item is CardSlotViewModel card)
        {
            _ = card.LoadImageAsync();
        }
    }

    private async Task<string?> ResolveCardbackConflictAsync(IReadOnlyList<CardbackOption> options)
    {
        var dialog = new CardbackConflictDialog(options) { XamlRoot = Content.XamlRoot };
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? dialog.SelectedCardbackId
            : null;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        await new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        }.ShowAsync();
    }
}
