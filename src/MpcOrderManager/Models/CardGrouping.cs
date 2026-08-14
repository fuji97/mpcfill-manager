namespace MpcOrderManager.Models;

/// <summary>One key's items from <see cref="CardGrouping.GroupPreservingOrder{T}"/>.</summary>
public sealed class CardGroup<T>(string key, List<T> items)
{
    public string Key { get; } = key;
    public IReadOnlyList<T> Items { get; } = items;
}

/// <summary>
/// Groups a flat sequence by key while preserving both the order keys are first seen in and the
/// original relative order of items within each group — unlike LINQ's <c>GroupBy</c>, which does
/// preserve item order but whose group order is easy to get wrong when re-implemented ad hoc.
/// </summary>
public static class CardGrouping
{
    public static List<CardGroup<T>> GroupPreservingOrder<T>(IEnumerable<T> items, Func<T, string> keySelector)
    {
        var order = new List<string>();
        var buckets = new Dictionary<string, List<T>>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = [];
                buckets[key] = bucket;
                order.Add(key);
            }

            bucket.Add(item);
        }

        return order.Select(key => new CardGroup<T>(key, buckets[key])).ToList();
    }
}
