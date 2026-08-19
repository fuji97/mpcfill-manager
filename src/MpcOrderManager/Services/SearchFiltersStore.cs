using System.Text.Json;

namespace MpcOrderManager.Services;

/// <summary>Persists the user's catalogue filters independently of any order or project file.</summary>
public sealed class SearchFiltersStore
{
    private const string FileName = "search-filters.json";
    private readonly string _path;

    public SearchFiltersStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            FileName);
    }

    /// <summary>Returns saved filters, or the catalogue defaults when no valid local cache exists.</summary>
    public SearchFilters Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SearchFilters>(File.ReadAllText(_path));
            return saved is null ? SearchFilters.Default : Normalize(saved);
        }
        catch (IOException)
        {
            return SearchFilters.Default;
        }
        catch (UnauthorizedAccessException)
        {
            return SearchFilters.Default;
        }
        catch (JsonException)
        {
            return SearchFilters.Default;
        }
    }

    /// <summary>Atomically replaces the local cache. Storage failures never block filtering.</summary>
    public void Save(SearchFilters filters)
    {
        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(Normalize(filters)));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (IOException)
        {
            // A read-only or temporarily unavailable profile must not stop the app from searching.
        }
        catch (UnauthorizedAccessException)
        {
            // A read-only or temporarily unavailable profile must not stop the app from searching.
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static SearchFilters Normalize(SearchFilters filters)
    {
        var minimumDpi = Math.Clamp(filters.MinimumDpi, 0, 1500);
        var maximumDpi = Math.Clamp(filters.MaximumDpi, 0, 1500);
        if (minimumDpi > maximumDpi) (minimumDpi, maximumDpi) = (maximumDpi, minimumDpi);

        return filters with
        {
            AllowedCardTypes = Clean(filters.AllowedCardTypes),
            MinimumDpi = minimumDpi,
            MaximumDpi = maximumDpi,
            MaximumSize = Math.Clamp(filters.MaximumSize, 1, 30),
            Languages = Clean(filters.Languages),
            IncludesTags = Clean(filters.IncludesTags),
            ExcludesTags = Clean(filters.ExcludesTags),
            ActiveSourcePks = filters.ActiveSourcePks?.Distinct().ToArray(),
        };
    }

    private static IReadOnlyList<string> Clean(IReadOnlyList<string> values) => values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
}
