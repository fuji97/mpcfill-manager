using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MpcOrderManager.Views;

/// <summary>One selectable image tile in a catalogue-picker grid (search results or cardbacks).</summary>
public sealed partial class PickerTile : ObservableObject
{
    [ObservableProperty] public partial BitmapImage? Image { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial bool IsSelected { get; set; }

    public PickerTile(string driveId)
    {
        DriveId = driveId;
    }

    public string DriveId { get; }

    public Visibility SelectionVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectionVisibility));
}
