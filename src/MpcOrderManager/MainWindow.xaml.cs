using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using MpcOrderManager.Views;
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
