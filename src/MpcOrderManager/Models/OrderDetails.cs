namespace MpcOrderManager.Models;

/// <summary>
/// The &lt;details&gt; block. Quantity and bracket are derived from the slot list,
/// never carried over from a source file — see <see cref="Services.BracketCalculator"/>.
/// </summary>
public sealed class OrderDetails
{
    public const string DefaultStock = "(S33) Superior Smooth";

    public string Stock { get; set; } = DefaultStock;
    public bool Foil { get; set; }

    /// <summary>Stock values offered in the details panel; the first two appear in the real corpus.</summary>
    public static readonly string[] KnownStocks =
    [
        "(S30) Standard Smooth",
        "(S33) Superior Smooth",
        "(S27) Standard Linen",
        "(M31) Premium Smooth",
    ];
}
