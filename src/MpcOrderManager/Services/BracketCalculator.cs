namespace MpcOrderManager.Services;

/// <summary>
/// MPC order size brackets. Values match the Brackets array in mpc-autofill's own
/// frontend constants, and reproduce the qty -> bracket pairing in all 12 sample orders.
/// </summary>
public static class BracketCalculator
{
    public static readonly int[] Brackets =
        [18, 36, 55, 72, 90, 108, 126, 144, 162, 180, 198, 216, 234, 396, 504, 612];

    public static int ProjectMaxSize => Brackets[^1];

    /// <summary>Smallest bracket that fits <paramref name="quantity"/>; clamps to the largest bracket when over capacity.</summary>
    public static int ForQuantity(int quantity)
    {
        foreach (var bracket in Brackets)
        {
            if (quantity <= bracket)
            {
                return bracket;
            }
        }

        return ProjectMaxSize;
    }

    /// <summary>True when the order exceeds what a single MPC project can hold.</summary>
    public static bool ExceedsMaxSize(int quantity) => quantity > ProjectMaxSize;
}
