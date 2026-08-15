using CommunityToolkit.Mvvm.ComponentModel;

namespace MpcOrderManager.Views;

/// <summary>One checkable row in the search dialog's source (contributor) picker flyout.</summary>
public sealed partial class SourceCheckItem : ObservableObject
{
    [ObservableProperty] public partial bool IsChecked { get; set; } = true;

    public SourceCheckItem(int pk, string name)
    {
        Pk = pk;
        Name = name;
    }

    public int Pk { get; }
    public string Name { get; }
}
