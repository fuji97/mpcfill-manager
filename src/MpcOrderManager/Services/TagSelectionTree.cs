namespace MpcOrderManager.Services;

/// <summary>A catalogue tag annotated with whether it was selected in saved filters.</summary>
public sealed record TagSelectionNode(
    string Name,
    bool IsSelected,
    IReadOnlyList<TagSelectionNode> Children);

/// <summary>
/// Reconciles persisted tag names with the latest hierarchical tag catalogue. Keeping this
/// UI-free makes restoration deterministic and testable, including selections below the root.
/// </summary>
public static class TagSelectionTree
{
    public static IReadOnlyList<TagSelectionNode> Build(
        IReadOnlyList<TagOption> catalogue,
        IReadOnlyList<string> selectedTags)
    {
        var selected = selectedTags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownNames = Flatten(catalogue)
            .Select(tag => tag.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = catalogue.Select(tag => BuildNode(tag, selected)).ToList();

        // A tag can disappear from the remote catalogue without ceasing to be part of the
        // user's saved filters. Surface it as a checked root so it remains visible/removable.
        foreach (var tag in selectedTags.Where(tag => !string.IsNullOrWhiteSpace(tag)))
        {
            if (knownNames.Add(tag))
            {
                result.Add(new TagSelectionNode(tag, true, []));
            }
        }

        return result;
    }

    private static TagSelectionNode BuildNode(TagOption tag, HashSet<string> selected) =>
        new(tag.Name, selected.Contains(tag.Name), tag.Children.Select(child => BuildNode(child, selected)).ToList());

    private static IEnumerable<TagOption> Flatten(IEnumerable<TagOption> tags) =>
        tags.SelectMany(tag => new[] { tag }.Concat(Flatten(tag.Children)));
}
