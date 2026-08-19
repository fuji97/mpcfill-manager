using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>One checkable row in the search dialog's include/exclude tag picker flyouts.</summary>
public sealed partial class TagCheckItem : ObservableObject
{
    [ObservableProperty] public partial bool IsChecked { get; set; }

    public TagCheckItem(TagOption tag)
        : this(tag.Name)
    {
        foreach (var child in tag.Children)
        {
            Children.Add(new TagCheckItem(child));
        }
    }

    /// <summary>Creates a saved selection whose tag is not currently in the fetched catalogue.</summary>
    public TagCheckItem(string tag) => Tag = tag;

    public string Tag { get; }

    public ObservableCollection<TagCheckItem> Children { get; } = [];

    public override string ToString() => Tag;
}
