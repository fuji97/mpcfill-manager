namespace MpcOrderManager.Models;

/// <summary>
/// Order arithmetic over the flat slot list for inserting and moving cards. Pure so the
/// position rules can be tested without the WinUI view models that apply them.
/// </summary>
public static class CardOrdering
{
    /// <summary>Returns <paramref name="items"/> with each value of <paramref name="insertAfter"/> placed directly after its key.</summary>
    public static List<T> InsertAfter<T>(IReadOnlyList<T> items, IReadOnlyDictionary<T, T> insertAfter) where T : notnull
    {
        var result = new List<T>(items.Count + insertAfter.Count);
        foreach (var item in items)
        {
            result.Add(item);
            if (insertAfter.TryGetValue(item, out var inserted))
            {
                result.Add(inserted);
            }
        }

        return result;
    }

    /// <summary>
    /// Moves <paramref name="moving"/> to the end of <paramref name="targetGroup"/>, keeping their
    /// current relative order. Items already in the target group stay where they are; when the
    /// target group has no items yet, the moved ones are appended to the list.
    /// </summary>
    public static List<T> MoveToGroupEnd<T>(IReadOnlyList<T> items, IEnumerable<T> moving, Func<T, string> groupOf, string targetGroup)
    {
        var movingSet = moving.Where(item => groupOf(item) != targetGroup).ToHashSet();
        var result = items.Where(item => !movingSet.Contains(item)).ToList();
        var insertAt = result.FindLastIndex(item => groupOf(item) == targetGroup) + 1;
        result.InsertRange(insertAt == 0 ? result.Count : insertAt, items.Where(movingSet.Contains));
        return result;
    }
}
