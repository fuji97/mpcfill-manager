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
    /// current relative order. Items already in the target group stay where they are; an empty
    /// target group is placed per <see cref="InsertAtGroupEnd"/>.
    /// </summary>
    public static List<T> MoveToGroupEnd<T>(IReadOnlyList<T> items, IEnumerable<T> moving, Func<T, string> groupOf, string targetGroup, IReadOnlyList<string> groupOrder)
    {
        var movingSet = moving.Where(item => groupOf(item) != targetGroup).ToHashSet();
        var rest = items.Where(item => !movingSet.Contains(item)).ToList();
        return InsertAtGroupEnd(rest, items.Where(movingSet.Contains), groupOf, targetGroup, groupOrder);
    }

    /// <summary>
    /// Returns <paramref name="items"/> with <paramref name="inserted"/> after the last item of
    /// <paramref name="targetGroup"/>. When that group has no items, they go before the first item
    /// of any group following it in <paramref name="groupOrder"/>, else at the end, so the flat
    /// order keeps the group order across save and reopen.
    /// </summary>
    public static List<T> InsertAtGroupEnd<T>(IReadOnlyList<T> items, IEnumerable<T> inserted, Func<T, string> groupOf, string targetGroup, IReadOnlyList<string> groupOrder)
    {
        var result = items.ToList();
        var insertAt = result.FindLastIndex(item => groupOf(item) == targetGroup) + 1;
        if (insertAt == 0)
        {
            var following = groupOrder.SkipWhile(group => group != targetGroup).Skip(1).ToHashSet();
            insertAt = result.FindIndex(item => following.Contains(groupOf(item)));
            insertAt = insertAt < 0 ? result.Count : insertAt;
        }

        result.InsertRange(insertAt, inserted);
        return result;
    }
}
