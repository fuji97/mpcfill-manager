using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;

namespace MpcOrderManager.Views;

/// <summary>Shared editor for the session-wide mpcfill catalogue filters.</summary>
public sealed partial class SearchFiltersEditor : UserControl
{
    private static readonly (string Label, string Code)[] Languages =
    [
        ("All languages", ""), ("English", "EN"), ("German", "DE"), ("French", "FR"),
        ("Italian", "IT"), ("Spanish", "ES"), ("Portuguese", "PT"), ("Japanese", "JP"),
        ("Korean", "KO"), ("Chinese (Simplified)", "CS"), ("Chinese (Traditional)", "CT"), ("Russian", "RU"),
    ];

    private readonly MainViewModel _viewModel;
    private readonly SearchFilters _initialFilters;

    public SearchFiltersEditor(MainViewModel viewModel, SearchFilters? filters = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _initialFilters = filters ?? viewModel.CurrentSearchFilters;
        foreach (var (label, _) in Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = label });
        Seed(_initialFilters);
        Loaded += async (_, _) => { await LoadSourcesAsync(); await LoadTagsAsync(); };
    }

    public Notifier State { get; } = new();
    public ObservableCollection<SourceCheckItem> SourceItems { get; } = [];
    public ObservableCollection<TagCheckItem> IncludeTagItems { get; } = [];
    public ObservableCollection<TagCheckItem> ExcludeTagItems { get; } = [];
    public ObservableCollection<TagCheckItem> IncludeSelectedTags { get; } = [];
    public ObservableCollection<TagCheckItem> ExcludeSelectedTags { get; } = [];

    public SearchFilters BuildFilters()
    {
        var language = Languages[Math.Max(0, LanguageBox.SelectedIndex)].Code;
        return new SearchFilters
        {
            AllowedCardTypes = CardTypeChecks().Where(check => check.IsChecked == true).Select(check => (string)check.Tag).ToList(),
            MinimumDpi = (int)DpiRangeSelector.RangeStart,
            MaximumDpi = (int)DpiRangeSelector.RangeEnd,
            MaximumSize = (int)(double.IsNaN(MaxSizeBox.Value) ? 30 : MaxSizeBox.Value),
            Languages = string.IsNullOrEmpty(language) ? [] : [language],
            IncludesTags = Flatten(IncludeTagItems).Where(t => t.IsChecked).Select(t => t.Tag).ToList(),
            ExcludesTags = Flatten(ExcludeTagItems).Where(t => t.IsChecked).Select(t => t.Tag).ToList(),
            FuzzySearch = FuzzySearchBox.IsChecked == true,
            // If the source catalogue could not load, retain the saved selection rather than
            // replacing it with "all sources" when this dialog is applied.
            ActiveSourcePks = SourceItems.Count == 0
                ? _initialFilters.ActiveSourcePks
                : SourceItems.All(s => s.IsChecked) ? null : SourceItems.Where(s => s.IsChecked).Select(s => s.Pk).ToList(),
        };
    }

    private void Seed(SearchFilters filters)
    {
        var allowedTypes = filters.AllowedCardTypes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var check in CardTypeChecks()) check.IsChecked = allowedTypes.Contains((string)check.Tag);
        DpiRangeSelector.RangeStart = filters.MinimumDpi;
        DpiRangeSelector.RangeEnd = filters.MaximumDpi;
        MaxSizeBox.Value = filters.MaximumSize;
        FuzzySearchBox.IsChecked = filters.FuzzySearch;
        LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, item => item.Code == (filters.Languages.FirstOrDefault() ?? "")));
        UpdateDpiRangeLabel();
    }

    private async Task LoadSourcesAsync()
    {
        try
        {
            var active = _initialFilters.ActiveSourcePks;
            foreach (var source in await _viewModel.GetSourcesAsync())
            {
                var item = new SourceCheckItem(source.Pk, source.Name) { IsChecked = active is null || active.Contains(source.Pk) };
                item.PropertyChanged += (_, _) => UpdateSourcesSummary();
                SourceItems.Add(item);
            }
            UpdateSourcesSummary();
        }
        catch (Exception) { }
    }

    private async Task LoadTagsAsync()
    {
        IReadOnlyList<TagOption> tags = [];
        try
        {
            tags = await _viewModel.GetTagsAsync();
        }
        catch (Exception) { }

        // Saved tags remain active and removable even while the remote catalogue is unavailable
        // or no longer returns a tag that was selected in a previous session.
        PopulateTags(IncludeTagItems, IncludeTagsTree, tags, _initialFilters.IncludesTags, UpdateIncludeTags);
        PopulateTags(ExcludeTagItems, ExcludeTagsTree, tags, _initialFilters.ExcludesTags, UpdateExcludeTags);
        UpdateIncludeTags(); UpdateExcludeTags();
    }

    private static void PopulateTags(ObservableCollection<TagCheckItem> items, TreeView tree, IReadOnlyList<TagOption> tags, IReadOnlyList<string> selected, Action changed)
    {
        var selectedSet = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalogueTags = FlattenTags(tags).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            var item = CreateTagItem(tag, selectedSet, changed); items.Add(item);
            var node = CreateNode(item); tree.RootNodes.Add(node);
        }

        foreach (var tag in selected.Where(tag => !catalogueTags.Contains(tag)))
        {
            var item = new TagCheckItem(tag) { IsChecked = true };
            item.PropertyChanged += (_, _) => changed();
            items.Add(item);
            var node = CreateNode(item); tree.RootNodes.Add(node);
        }
    }

    private static TagCheckItem CreateTagItem(TagOption tag, HashSet<string> selected, Action changed)
    {
        var item = new TagCheckItem(tag) { IsChecked = selected.Contains(tag.Name) };
        item.PropertyChanged += (_, _) => changed();
        foreach (var child in item.Children) Subscribe(child, changed);
        return item;
    }
    private static void Subscribe(TagCheckItem item, Action changed) { item.PropertyChanged += (_, _) => changed(); foreach (var child in item.Children) Subscribe(child, changed); }
    private static TreeViewNode CreateNode(TagCheckItem item) { var node = new TreeViewNode { Content = item }; foreach (var child in item.Children) node.Children.Add(CreateNode(child)); return node; }
    private static IEnumerable<TagCheckItem> Flatten(IEnumerable<TagCheckItem> items) => items.SelectMany(item => new[] { item }.Concat(Flatten(item.Children)));
    private static IEnumerable<string> FlattenTags(IEnumerable<TagOption> tags) => tags.SelectMany(tag => new[] { tag.Name }.Concat(FlattenTags(tag.Children)));
    private void OnRemoveIncludeTagClicked(object sender, RoutedEventArgs e) => RemoveTag(IncludeTagItems, IncludeTagsTree, sender);
    private void OnRemoveExcludeTagClicked(object sender, RoutedEventArgs e) => RemoveTag(ExcludeTagItems, ExcludeTagsTree, sender);
    private static void RemoveTag(IEnumerable<TagCheckItem> items, TreeView tree, object sender)
    {
        if (sender is not Button { CommandParameter: string tag }) return;

        var item = Flatten(items).FirstOrDefault(candidate => string.Equals(candidate.Tag, tag, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;

        item.IsChecked = false;
    }
    private void OnSelectAllSourcesClicked(object sender, RoutedEventArgs e) { foreach (var source in SourceItems) source.IsChecked = true; UpdateSourcesSummary(); }
    private void OnSelectNoSourcesClicked(object sender, RoutedEventArgs e) { foreach (var source in SourceItems) source.IsChecked = false; UpdateSourcesSummary(); }
    private IEnumerable<CheckBox> CardTypeChecks() => [CardTypeCheck, CardbackTypeCheck, TokenTypeCheck];
    private void OnDpiRangeChanged(object sender, RangeChangedEventArgs e) => UpdateDpiRangeLabel();
    private void UpdateDpiRangeLabel() => State.DpiRangeLabel = $"DPI range ({(int)DpiRangeSelector.RangeStart}–{(int)DpiRangeSelector.RangeEnd})";
    private void UpdateSourcesSummary() => State.SourcesSummary = SourceItems.Count == 0 || SourceItems.All(s => s.IsChecked) ? "All sources" : $"{SourceItems.Count(s => s.IsChecked)} of {SourceItems.Count} sources";
    private void UpdateIncludeTags()
    {
        UpdateSelectedTags(IncludeTagItems, IncludeSelectedTags);
        State.IncludeTagsSummary = Summary(IncludeTagItems, "Include tags");
    }
    private void UpdateExcludeTags()
    {
        UpdateSelectedTags(ExcludeTagItems, ExcludeSelectedTags);
        State.ExcludeTagsSummary = Summary(ExcludeTagItems, "Exclude tags");
    }
    private static void UpdateSelectedTags(IEnumerable<TagCheckItem> items, ObservableCollection<TagCheckItem> selectedTags)
    {
        selectedTags.Clear();
        foreach (var item in Flatten(items).Where(item => item.IsChecked)) selectedTags.Add(item);
    }
    private static string Summary(IEnumerable<TagCheckItem> items, string placeholder) { var count = Flatten(items).Count(t => t.IsChecked); return count == 0 ? placeholder : $"{count} selected"; }

    public sealed class Notifier : ObservableObject
    {
        private string _cardTypesSummary = "All types", _sourcesSummary = "All sources", _dpiRangeLabel = "DPI range (0–1500)", _includeTagsSummary = "Include tags", _excludeTagsSummary = "Exclude tags";
        public string CardTypesSummary { get => _cardTypesSummary; set => SetProperty(ref _cardTypesSummary, value); }
        public string SourcesSummary { get => _sourcesSummary; set => SetProperty(ref _sourcesSummary, value); }
        public string DpiRangeLabel { get => _dpiRangeLabel; set => SetProperty(ref _dpiRangeLabel, value); }
        public string IncludeTagsSummary { get => _includeTagsSummary; set => SetProperty(ref _includeTagsSummary, value); }
        public string ExcludeTagsSummary { get => _excludeTagsSummary; set => SetProperty(ref _excludeTagsSummary, value); }
    }
}
