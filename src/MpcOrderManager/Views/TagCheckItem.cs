using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>One checkable row in the search dialog's include/exclude tag picker flyouts.</summary>
public sealed partial class TagCheckItem : ObservableObject
{
    [ObservableProperty] public partial bool IsChecked { get; set; }

    public TagCheckItem(TagOption tag)
    {
        Tag = tag.Name;
        foreach (var child in tag.Children)
        {
            Children.Add(new TagCheckItem(child));
        }
    }

    public string Tag { get; }

    public ObservableCollection<TagCheckItem> Children { get; } = [];

    public override string ToString() => Tag;
}
