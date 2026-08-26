using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

/// <summary>Edits the order-wide print settings without crowding the workspace control bar.</summary>
public sealed class ProjectSettingsDialog : ContentDialog
{
    private readonly MainViewModel _viewModel;
    private readonly ComboBox _stockSelector;
    private readonly CheckBox _foilCheckBox;

    public ProjectSettingsDialog(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        Title = "Project settings";
        PrimaryButtonText = "Apply";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMinWidth"] = 420d;
        PrimaryButtonClick += OnPrimaryButtonClick;

        _stockSelector = new ComboBox
        {
            ItemsSource = viewModel.StockOptions,
            SelectedItem = viewModel.Stock,
            MinWidth = 280,
        };
        _foilCheckBox = new CheckBox
        {
            Content = "Foil finish",
            IsChecked = viewModel.Foil,
        };

        Content = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Card stock" },
                        _stockSelector,
                    },
                },
                _foilCheckBox,
            },
        };
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_stockSelector.SelectedItem is string stock)
        {
            _viewModel.Stock = stock;
        }

        _viewModel.Foil = _foilCheckBox.IsChecked == true;
    }
}
