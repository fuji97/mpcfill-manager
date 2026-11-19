using System.Text.Json.Serialization;

namespace MpcOrderManager.Models;

/// <summary>
/// A card back: a Drive image (<see cref="Id"/>/<see cref="Name"/>/<see cref="Query"/>), or a
/// custom local image plus the placeholder identity it borrows. All fields empty means no back.
/// Used for group backs, the app-wide default card back, and as a view of card back overrides.
/// </summary>
public sealed record CardBack(string? Id, string? Name = null, string? Query = null, string? CustomImagePath = null)
{
    public static CardBack None { get; } = new((string?)null);

    [JsonIgnore]
    public bool HasCustomImage => !string.IsNullOrWhiteSpace(CustomImagePath);

    [JsonIgnore]
    public bool IsEmpty => !HasCustomImage && string.IsNullOrWhiteSpace(Id);

    /// <summary>The printed image's identity: the local file for a custom back, else the Drive id.</summary>
    [JsonIgnore]
    public string Key => HasCustomImage ? "\0local\0" + CustomImagePath : Id?.Trim() ?? string.Empty;

    /// <summary>True when both print the same image, whatever their names or queries.</summary>
    public bool IsSameAs(CardBack other) => string.Equals(Key, other.Key, StringComparison.Ordinal);
}
