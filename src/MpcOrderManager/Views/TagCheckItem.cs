using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MpcOrderManager.Views;

/// <summary>One checkable row in the search dialog's include/exclude tag picker flyouts.</summary>
public sealed partial class TagCheckItem : ObservableObject
{
    [ObservableProperty] public partial bool IsChecked { get; set; }

    /// <summary>Creates one row; the reconciled hierarchy is assembled by <c>SearchFiltersEditor</c>.</summary>
    public TagCheckItem(string tag) => Tag = tag;

    public string Tag { get; }

    public ObservableCollection<TagCheckItem> Children { get; } = [];

    public override string ToString() => Tag;
}
