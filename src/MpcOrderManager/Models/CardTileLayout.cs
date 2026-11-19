namespace MpcOrderManager.Models;

/// <summary>The card-grid size steps and the whole-column math that snaps group width to them.</summary>
public static class CardTileLayout
{
    /// <summary>Tile widths in DIP, smallest to largest; the index is the persisted size step.</summary>
    public static IReadOnlyList<double> TileWidths { get; } = [120, 160, 200, 250, 300];

    /// <summary>200 DIP, the size the grid used before sizes were adjustable.</summary>
    public const int DefaultSizeStep = 2;

    /// <summary>Widest tile area a group grows to, however wide the window is.</summary>
    public const double MaxTileAreaWidth = 1600;

    /// <summary>The GridViewItem's right margin between neighbouring tiles.</summary>
    public const double TileGutter = 4;

    public static bool IsValidStep(int step) => step >= 0 && step < TileWidths.Count;

    public static int ClampStep(int step) => Math.Clamp(step, 0, TileWidths.Count - 1);

    public static double TileWidth(int step) => TileWidths[ClampStep(step)];

    /// <summary>Horizontal space one column takes: the tile plus its gutter.</summary>
    public static double TileStride(int step) => TileWidth(step) + TileGutter;

    /// <summary>The most whole columns that fit <paramref name="availableWidth"/>, capped at <see cref="MaxTileAreaWidth"/>, never fewer than one.</summary>
    public static int Columns(double availableWidth, int step) =>
        Math.Max(1, (int)Math.Floor(Math.Min(availableWidth, MaxTileAreaWidth) / TileStride(step)));
}
