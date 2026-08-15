using CommunityToolkit.Mvvm.ComponentModel;

namespace MpcOrderManager.Views;

/// <summary>One checkable row in the search dialog's include/exclude tag picker flyouts.</summary>
public sealed partial class TagCheckItem : ObservableObject
{
    [ObservableProperty] public partial bool IsChecked { get; set; }

    public TagCheckItem(string tag)
    {
        Tag = tag;
    }

    public string Tag { get; }
}
