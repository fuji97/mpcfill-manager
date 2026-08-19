using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class SearchFiltersStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"MpcOrderManagerTests-{Guid.NewGuid():N}");

    [Fact]
    public void SaveThenLoad_RestoresEveryFilter()
    {
        var store = new SearchFiltersStore(Path.Combine(_directory, "search-filters.json"));
        var filters = new SearchFilters
        {
            AllowedCardTypes = ["TOKEN"],
            MinimumDpi = 300,
            MaximumDpi = 600,
            MaximumSize = 10,
            Languages = ["IT"],
            IncludesTags = ["Foil"],
            ExcludesTags = ["Modern"],
            FuzzySearch = true,
            FilterCardbacks = true,
            ActiveSourcePks = [3, 7],
        };

        store.Save(filters);

        var loaded = store.Load();
        Assert.Equal(filters.AllowedCardTypes, loaded.AllowedCardTypes);
        Assert.Equal(filters.MinimumDpi, loaded.MinimumDpi);
        Assert.Equal(filters.MaximumDpi, loaded.MaximumDpi);
        Assert.Equal(filters.MaximumSize, loaded.MaximumSize);
        Assert.Equal(filters.Languages, loaded.Languages);
        Assert.Equal(filters.IncludesTags, loaded.IncludesTags);
        Assert.Equal(filters.ExcludesTags, loaded.ExcludesTags);
        Assert.Equal(filters.FuzzySearch, loaded.FuzzySearch);
        Assert.Equal(filters.FilterCardbacks, loaded.FilterCardbacks);
        Assert.Equal(filters.ActiveSourcePks, loaded.ActiveSourcePks);
    }

    [Fact]
    public void Load_MissingOrInvalidCache_ReturnsDefaults()
    {
        var path = Path.Combine(_directory, "search-filters.json");
        var store = new SearchFiltersStore(path);

        Assert.Equal(SearchFilters.Default, store.Load());

        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "not json");

        Assert.Equal(SearchFilters.Default, store.Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
