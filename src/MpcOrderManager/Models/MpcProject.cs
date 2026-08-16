namespace MpcOrderManager.Models;

/// <summary>
/// The state a <c>.mpcproj</c> file captures: the order itself plus provenance (the full paths
/// of the source XML files it was built from). Unlike <see cref="MpcOrder.SourceFiles"/> (bare
/// names, kept for grid badges), <see cref="SourceFilePaths"/> holds full paths so a project can
/// remember exactly where its sources came from.
/// </summary>
public sealed class MpcProject
{
    public required MpcOrder Order { get; init; }

    public List<string> SourceFilePaths { get; init; } = [];

    /// <summary>
    /// Names of groups the user created explicitly (via "New group…") that currently hold no
    /// cards. Mirrors <c>MainViewModel._explicitGroups</c> — without this, an empty explicit
    /// group has no cards to carry its name through <see cref="Order"/>'s slots and would
    /// silently vanish on save/reload.
    /// </summary>
    public List<string> EmptyExplicitGroups { get; init; } = [];
}
