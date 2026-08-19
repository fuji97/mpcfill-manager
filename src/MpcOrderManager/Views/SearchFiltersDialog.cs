using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

/// <summary>Host for applying the shared filters without starting an image search.</summary>
public sealed class SearchFiltersDialog : ContentDialog
{
    public SearchFiltersDialog(MainViewModel viewModel)
    {
        Title = "Global filters";
        PrimaryButtonText = "Apply";
        CloseButtonText = "Cancel";
        // ContentDialog's template reads these resource keys rather than Width. The default
        // maximum is too narrow for all four filter columns and clips the right-hand controls.
        Resources["ContentDialogMaxWidth"] = 980d;
        Resources["ContentDialogMaxHeight"] = 720d;
        Editor = new SearchFiltersEditor(viewModel);
        Content = Editor;
    }

    public SearchFiltersEditor Editor { get; }
}
