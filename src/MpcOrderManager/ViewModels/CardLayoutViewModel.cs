using CommunityToolkit.Mvvm.ComponentModel;
using MpcOrderManager.Models;

namespace MpcOrderManager.ViewModels;

/// <summary>
/// Card-grid sizes shared by every tile and group template. One instance, owned by
/// <see cref="MainViewModel"/> and handed to each item view model as <c>Layout</c>, so templates
/// can <c>x:Bind Layout.*</c> without converters.
/// </summary>
public sealed partial class CardLayoutViewModel : ObservableObject
{
    // GridView Padding="8,12,4,0" plus 1 DIP so layout rounding never wraps the last column.
    private const double GridHorizontalChrome = 13;

    // The Expander's 16 DIP content padding and 1 DIP border on each side.
    private const double ExpanderHorizontalChrome = 34;

    [ObservableProperty] public partial int SizeStep { get; set; }

    /// <summary>
    /// Width the group list offers each group, after its own padding and scrollbar. Zero until the
    /// list's first SizeChanged; <see cref="Columns"/> stays at least 1 meanwhile.
    /// </summary>
    [ObservableProperty] public partial double AvailableWidth { get; set; }

    public CardLayoutViewModel(int sizeStep)
    {
        SizeStep = CardTileLayout.ClampStep(sizeStep);
    }

    public double TileWidth => CardTileLayout.TileWidth(SizeStep);

    /// <summary>The tile's image area: the tile minus its 2 DIP padding on each side.</summary>
    public double ImageWidth => TileWidth - 4;

    public double ImageHeight => ImageWidth * 274 / 196;

    public double CardHeight => ImageWidth * 273.5 / 196;

    public int Columns => CardTileLayout.Columns(AvailableWidth - ExpanderHorizontalChrome - GridHorizontalChrome, SizeStep);

    public double GroupGridWidth => Columns * CardTileLayout.TileStride(SizeStep) + GridHorizontalChrome;

    public double GroupWidth => GroupGridWidth + ExpanderHorizontalChrome;

    partial void OnSizeStepChanged(int value)
    {
        OnPropertyChanged(nameof(TileWidth));
        OnPropertyChanged(nameof(ImageWidth));
        OnPropertyChanged(nameof(ImageHeight));
        OnPropertyChanged(nameof(CardHeight));
        OnGroupWidthChanged();
    }

    partial void OnAvailableWidthChanged(double value) => OnGroupWidthChanged();

    private void OnGroupWidthChanged()
    {
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(GroupGridWidth));
        OnPropertyChanged(nameof(GroupWidth));
    }
}
