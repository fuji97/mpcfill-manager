namespace MpcOrderManager.Models;

/// <summary>
/// The Drive identity a local image stands in for. Keeping this value object UI-free makes the
/// front and global-cardback paths use the same placeholder rules.
/// </summary>
public sealed record CustomImagePlaceholder(string Path, string Id, string? Name, string? Query)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}
