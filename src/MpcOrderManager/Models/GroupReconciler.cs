using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace MpcOrderManager.Models;

/// Keeps one group object per group key across rebuilds of the grouped card view, so per-group
/// view state (expanded/collapsed) and the bound list's items survive card changes, filters and renames.
public sealed class GroupReconciler<TCard, TGroup>(
    Func<TCard, string> keyOf, Func<string, TGroup> create, Action<TGroup, IReadOnlyList<TCard>> show)
    where TGroup : class
{
    private readonly Dictionary<string, TGroup> _byKey = new(StringComparer.Ordinal);

    public ObservableCollection<TGroup> Groups { get; } = [];

    public IEnumerable<TGroup> Known => _byKey.Values;

    public bool TryGet(string key, [MaybeNullWhen(false)] out TGroup group) => _byKey.TryGetValue(key, out group);

    /// <summary>
    /// Makes <see cref="Groups"/> match <paramref name="visibleCards"/> (plus <paramref name="keepEmpty"/>
    /// keys) in <paramref name="groupOrder"/>, which gains any key it did not list yet.
    /// </summary>
    public void Rebuild(IEnumerable<TCard> allCards, IEnumerable<TCard> visibleCards, IEnumerable<string> keepEmpty, List<string> groupOrder)
    {
        var shown = CardGrouping.GroupPreservingOrder(visibleCards, keyOf)
            .ToDictionary(group => group.Key, group => group.Items, StringComparer.Ordinal);
        foreach (var key in keepEmpty)
        {
            shown.TryAdd(key, Array.Empty<TCard>());
        }

        foreach (var key in shown.Keys)
        {
            if (!groupOrder.Contains(key, StringComparer.Ordinal))
            {
                groupOrder.Add(key);
            }
        }

        var desired = new List<TGroup>();
        foreach (var key in groupOrder.Where(shown.ContainsKey))
        {
            if (!_byKey.TryGetValue(key, out var group))
            {
                group = create(key);
                _byKey[key] = group;
            }

            show(group, shown[key]);
            desired.Add(group);
        }

        // Do not clear and repopulate the bound collection. Besides creating unnecessary work,
        // that briefly removes every Expander from the visual tree whenever cards refresh. That
        // makes a header interaction look like its group disappeared, and can interrupt the
        // Expander's own expand/collapse transition. Keep the same group view-model instances
        // and reconcile their positions instead.
        for (var index = 0; index < desired.Count; index++)
        {
            var group = desired[index];
            if (index < Groups.Count && ReferenceEquals(Groups[index], group))
            {
                continue;
            }

            var currentIndex = Groups.IndexOf(group);
            if (currentIndex >= 0)
            {
                Groups.Move(currentIndex, index);
            }
            else
            {
                Groups.Insert(index, group);
            }
        }

        while (Groups.Count > desired.Count)
        {
            Groups.RemoveAt(Groups.Count - 1);
        }

        // A group hidden by a filter keeps its object (and so its expansion); only a group with no cards and no reason to stay empty is forgotten.
        var live = allCards.Select(keyOf).ToHashSet(StringComparer.Ordinal);
        live.UnionWith(shown.Keys);
        foreach (var stale in _byKey.Keys.Where(key => !live.Contains(key)).ToList())
        {
            _byKey.Remove(stale);
        }
    }

    /// <summary>Moves a group's object to a new key, keeping it (and its view state) alive.</summary>
    public void Rename(string oldKey, string newKey)
    {
        if (_byKey.Remove(oldKey, out var group))
        {
            _byKey[newKey] = group;
        }
    }

    public void Reset()
    {
        _byKey.Clear();
        Groups.Clear();
    }
}
