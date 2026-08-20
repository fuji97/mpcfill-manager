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
    private readonly bool _compactLayout;
    private bool _tagsInitialized;

    public SearchFiltersEditor(MainViewModel viewModel, SearchFilters? filters = null, bool compactLayout = false)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _initialFilters = filters ?? viewModel.CurrentSearchFilters;
        _compactLayout = compactLayout;
        if (_compactLayout)
        {
            ConfigureCompactLayout();
        }
        foreach (var (label, _) in Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = label });
        Seed(_initialFilters);
        Loaded += async (_, _) =>
            await Task.WhenAll(LoadSourcesAsync(), LoadTagsAsync()).ConfigureAwait(true);
    }

    private void ConfigureCompactLayout()
    {
        StackVertically(TopFilters, 12, CardTypesSection, DpiSection, CatalogueSection);
        StackVertically(TagFilters, 20, IncludeTagsSection, ExcludeTagsSection);
    }

    private static void StackVertically(Grid grid, double rowSpacing, params FrameworkElement[] sections)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnSpacing = 0;
        grid.RowSpacing = rowSpacing;
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        for (var index = 0; index < sections.Length; index++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(sections[index], 0);
            Grid.SetRow(sections[index], index);
        }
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
            // Loading the remote catalogue is asynchronous. Applying/closing before it finishes
            // must retain the persisted selections instead of replacing them with empty lists.
            IncludesTags = _tagsInitialized
                ? Flatten(IncludeTagItems).Where(t => t.IsChecked).Select(t => t.Tag).ToList()
                : _initialFilters.IncludesTags,
            ExcludesTags = _tagsInitialized
                ? Flatten(ExcludeTagItems).Where(t => t.IsChecked).Select(t => t.Tag).ToList()
                : _initialFilters.ExcludesTags,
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
        _tagsInitialized = true;
        UpdateIncludeTags(); UpdateExcludeTags();
    }

    private static void PopulateTags(ObservableCollection<TagCheckItem> items, TreeView tree, IReadOnlyList<TagOption> tags, IReadOnlyList<string> selected, Action changed)
    {
        foreach (var tag in TagSelectionTree.Build(tags, selected))
        {
            var item = CreateTagItem(tag, changed); items.Add(item);
            var node = CreateNode(item); tree.RootNodes.Add(node);
            RestoreSelectedTagNodes(tree, node);
        }
    }

    private static TagCheckItem CreateTagItem(TagSelectionNode tag, Action changed)
    {
        var item = new TagCheckItem(tag.Name) { IsChecked = tag.IsSelected };
        item.PropertyChanged += (_, _) => changed();
        foreach (var child in tag.Children) item.Children.Add(CreateTagItem(child, changed));
        return item;
    }
    private static TreeViewNode CreateNode(TagCheckItem item) { var node = new TreeViewNode { Content = item }; foreach (var child in item.Children) node.Children.Add(CreateNode(child)); return node; }
    private static IEnumerable<TagCheckItem> Flatten(IEnumerable<TagCheckItem> items) => items.SelectMany(item => new[] { item }.Concat(Flatten(item.Children)));

    private static void RestoreSelectedTagNodes(TreeView tree, TreeViewNode node)
    {
        if (node.Content is TagCheckItem { IsChecked: true }) tree.SelectedNodes.Add(node);
        foreach (var child in node.Children) RestoreSelectedTagNodes(tree, child);
    }

    private void OnTagTreeSelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        foreach (var added in args.AddedItems)
        {
            if (TagItemFromTreeSelection(added) is { } item) item.IsChecked = true;
        }
        foreach (var removed in args.RemovedItems)
        {
            if (TagItemFromTreeSelection(removed) is { } item) item.IsChecked = false;
        }
    }

    private static TagCheckItem? TagItemFromTreeSelection(object item) => item switch
    {
        TagCheckItem tag => tag,
        TreeViewNode { Content: TagCheckItem tag } => tag,
        _ => null,
    };
    private void OnRemoveIncludeTagClicked(object sender, RoutedEventArgs e) => RemoveTag(IncludeTagItems, IncludeTagsTree, sender);
    private void OnRemoveExcludeTagClicked(object sender, RoutedEventArgs e) => RemoveTag(ExcludeTagItems, ExcludeTagsTree, sender);
    private static void RemoveTag(IEnumerable<TagCheckItem> items, TreeView tree, object sender)
    {
        if (sender is not Button { CommandParameter: string tag }) return;

        var item = Flatten(items).FirstOrDefault(candidate => string.Equals(candidate.Tag, tag, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;

        item.IsChecked = false;
        var node = FindNode(tree.RootNodes, item);
        if (node is not null) tree.SelectedNodes.Remove(node);
    }
    private static TreeViewNode? FindNode(IEnumerable<TreeViewNode> nodes, TagCheckItem item)
    {
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node.Content, item)) return node;
            if (FindNode(node.Children, item) is { } found) return found;
        }
        return null;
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
