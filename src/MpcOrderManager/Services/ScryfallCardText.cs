namespace MpcOrderManager.Services;

/// <summary>One face's rules text as the card details window shows it.</summary>
public sealed record ScryfallFaceText(string Title, string? TypeLine, string? OracleText, string? Stats);

/// <summary>Display text for Scryfall cards, shared by the picker and the card details window.</summary>
public static class ScryfallCardText
{
    /// <summary>Both faces of a multi-face card, otherwise the card itself.</summary>
    public static IReadOnlyList<ScryfallFaceText> Faces(ScryfallCard card) =>
        card.CardFaces is { Count: > 0 } faces
            ? faces.Select(f => Face(f.Name, f.ManaCost, f.TypeLine, f.OracleText, f.Power, f.Toughness, f.Loyalty)).ToList()
            : [Face(card.Name, card.ManaCost, card.TypeLine, card.OracleText, card.Power, card.Toughness, card.Loyalty)];

    /// <summary>"Dominaria United · #263 · Rare · Mark Tedin"; missing parts are left out.</summary>
    public static string PrintingCaption(ScryfallCard card) => string.Join(" · ", new[]
    {
        card.SetName,
        string.IsNullOrWhiteSpace(card.CollectorNumber) ? null : "#" + card.CollectorNumber,
        Rarity(card),
        card.Artist,
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>Scryfall's lower-case rarity ("mythic") capitalised for display.</summary>
    public static string? Rarity(ScryfallCard card) =>
        string.IsNullOrWhiteSpace(card.Rarity) ? null : char.ToUpperInvariant(card.Rarity[0]) + card.Rarity[1..];

    private static ScryfallFaceText Face(
        string name, string? manaCost, string? typeLine, string? oracleText, string? power, string? toughness, string? loyalty) =>
        new(
            string.IsNullOrWhiteSpace(manaCost) ? name : $"{name}  {manaCost}",
            typeLine,
            oracleText,
            power is not null && toughness is not null ? $"{power}/{toughness}"
                : loyalty is not null ? $"Loyalty {loyalty}"
                : null);
}
