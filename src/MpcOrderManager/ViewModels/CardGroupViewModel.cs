using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MpcOrderManager.ViewModels;

/// <summary>
/// One collapsible section of the card grid — every <see cref="CardSlotViewModel"/> that shares
/// a source XML file. Reused by <see cref="MainViewModel"/> across refreshes (keyed by
/// <see cref="SourceFile"/>) so <see cref="IsExpanded"/> survives deletes, filter toggles, and
/// loading more files.
/// </summary>
public sealed partial class CardGroupViewModel : ObservableObject
{
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;

    public CardGroupViewModel(string sourceFile, CardLayoutViewModel layout)
    {
        SourceFile = sourceFile;
        Layout = layout;
        Cards.CollectionChanged += OnCardsChanged;
    }

    public string SourceFile { get; }

    /// <summary>Shared group width, so the group template can bind it without a converter.</summary>
    public CardLayoutViewModel Layout { get; }

    public ObservableCollection<CardSlotViewModel> Cards { get; } = [];

    public string CountText => $"{Cards.Count} card{(Cards.Count == 1 ? "" : "s")}";

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(CountText));
}
