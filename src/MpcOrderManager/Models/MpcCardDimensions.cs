namespace MpcOrderManager.Models;

/// <summary>
/// Canonical 63 x 88 mm MPC card geometry at 300 DPI. These are the dimensions from MPC's
/// American-poker template: artwork includes 36 px of bleed on every side, while the finished
/// card is the trim rectangle inside it.
/// </summary>
public static class MpcCardDimensions
{
    public const int SafeWidth = 684;
    public const int SafeHeight = 981;
    public const int TrimWidth = 744;
    public const int TrimHeight = 1038;
    public const int FullBleedWidth = 816;
    public const int FullBleedHeight = 1110;
    public const int Bleed = 36;

    public const double TrimAspectRatio = (double)TrimWidth / TrimHeight;
    public const double FullBleedAspectRatio = (double)FullBleedWidth / FullBleedHeight;
    public const double FullBleedToTrimWidth = (double)FullBleedWidth / TrimWidth;
    public const double FullBleedToTrimHeight = (double)FullBleedHeight / TrimHeight;
}
