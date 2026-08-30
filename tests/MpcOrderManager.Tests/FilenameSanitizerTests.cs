using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

/// <summary>
/// The expected values here were produced by running the real Python
/// <c>sanitize_filename.sanitize</c> (the exact function the mpc-autofill desktop tool calls)
/// over the same inputs and diffing the results. If one of these ever fails, our exported
/// <c>cards/</c> file names have drifted from what the tool looks for, which makes it silently
/// re-download images and discard the user's custom ones.
/// </summary>
public class FilenameSanitizerTests
{
    [Theory]
    // Ordinary names pass through untouched.
    [InlineData("Mana Vault (Borderless Mark Tedin).png", "Mana Vault (Borderless Mark Tedin).png")]
    [InlineData("Card (1a2B3c-_).PNG", "Card (1a2B3c-_).PNG")]
    [InlineData("name.with.many.dots.png", "name.with.many.dots.png")]
    // Blacklisted characters are removed, not replaced.
    [InlineData("a/b\\c:d*e?f\"g<h>i|j.png", "abcdefghij.png")]
    // Windows rejects trailing dots and spaces.
    [InlineData("trailing dots...", "trailing dots")]
    [InlineData("  spaced name  .png", "spaced name  .png")]
    // Reserved device names get a "__" prefix; the check is case-sensitive.
    [InlineData("CON", "__CON")]
    [InlineData("COM1", "__COM1")]
    [InlineData("LPT9", "__LPT9")]
    [InlineData("con", "con")]
    [InlineData("NUL.png", "NUL.png")]
    [InlineData("COM1.png", "COM1.png")]
    // All-dot names, and anything that empties out, become "__".
    [InlineData("...", "__")]
    [InlineData("", "__")]
    [InlineData("   ", "__")]
    // NFKD normalisation decomposes compatibility characters.
    [InlineData("ＡＢＣ.png", "ABC.png")]
    [InlineData("½ cup.png", "1⁄2 cup.png")]
    [InlineData("ﬁligature.png", "filigature.png")]
    public void MatchesPythonReference(string input, string expected) =>
        Assert.Equal(expected, FilenameSanitizer.Sanitize(input));

    /// <summary>
    /// Non-ASCII is preserved (the sanitiser is a blacklist, not a whitelist) but NFKD still
    /// decomposes it: "ド" becomes "ト" + a combining dakuten, so the result is a different
    /// string from the input even though it renders identically. Spelled out with explicit
    /// code points because the two forms are indistinguishable in an editor.
    /// </summary>
    [Fact]
    public void PreservesNonAsciiButStillDecomposesIt()
    {
        const string input = "\u30AB\u30FC\u30C9.png";           // precomposed ド
        const string expected = "\u30AB\u30FC\u30C8\u3099.png"; // ト + combining dakuten

        Assert.Equal(expected, FilenameSanitizer.Sanitize(input));
        Assert.NotEqual(input, FilenameSanitizer.Sanitize(input));
    }

    [Fact]
    public void StripsControlCharactersAndNul()
    {
        Assert.Equal("filename.png", FilenameSanitizer.Sanitize("file\0name.png"));
        Assert.Equal("bellring.png", FilenameSanitizer.Sanitize("bell\aring.png"));
        Assert.Equal("newlinehere.png", FilenameSanitizer.Sanitize("newline\nhere.png"));
        Assert.Equal("__", FilenameSanitizer.Sanitize(new string('\0', 5)));
    }

    [Fact]
    public void TruncatesToTwoHundredFiftyFiveKeepingTheExtension()
    {
        var result = FilenameSanitizer.Sanitize(new string('x', 300) + ".png");

        Assert.Equal(255, result.Length);
        Assert.EndsWith(".png", result);
        Assert.Equal(new string('x', 251), result[..251]);
    }

    [Fact]
    public void TruncatesNamesWithNoExtension()
    {
        var result = FilenameSanitizer.Sanitize(new string('y', 300));

        Assert.Equal(255, result.Length);
        Assert.Equal(new string('y', 255), result);
    }

    /// <summary>
    /// The Drive convention the desktop tool's own downloads produce, and the second path it
    /// checks when locating an image — so matching it is what makes a pre-populated folder count.
    /// </summary>
    [Theory]
    [InlineData("Mana Vault.png", "1AbC", "Mana Vault (1AbC).png")]
    [InlineData("Card.jpeg", "xyz-_9", "Card (xyz-_9).jpeg")]
    [InlineData("no-extension", "ID1", "no-extension (ID1)")]
    public void DriveImageFileNamePutsTheIdBeforeTheExtension(string name, string id, string expected) =>
        Assert.Equal(expected, FilenameSanitizer.DriveImageFileName(name, id));

    [Fact]
    public void MakeUniqueSuffixesCollisions()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal("card.png", FilenameSanitizer.MakeUnique("card.png", taken));
        Assert.Equal("card (2).png", FilenameSanitizer.MakeUnique("card.png", taken));
        Assert.Equal("card (3).png", FilenameSanitizer.MakeUnique("card.png", taken));
    }

    /// <summary>Collisions are resolved case-insensitively because Windows paths are.</summary>
    [Fact]
    public void MakeUniqueIsCaseInsensitive()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal("Card.png", FilenameSanitizer.MakeUnique("Card.png", taken));
        Assert.Equal("card (2).png", FilenameSanitizer.MakeUnique("card.png", taken));
    }

    [Fact]
    public void Sanitize_AstralCharacters_TruncatesByCodePointCount()
    {
        // Each emoji is 1 user-perceived character but 2 UTF-16 code units (surrogate pair).
        // 300 emojis = 300 code points = must be truncated to 255 code points.
        var emoji = "😀";
        var input = string.Concat(Enumerable.Repeat(emoji, 300));
        var result = FilenameSanitizer.Sanitize(input);
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(result);
        var count = 0;
        while (enumerator.MoveNext()) count++;
        Assert.Equal(255, count);
    }

    [Fact]
    public void MakeUnique_ResultStaysUnder255CodePoints()
    {
        var stem = string.Concat(Enumerable.Repeat("a", 250));
        var taken = new HashSet<string> { stem + ".png" };
        var result = FilenameSanitizer.MakeUnique(stem + ".png", taken);
        // The produced name fits in 255 code points.
        // The simpler invariant: the produced name fits in 255 code points.
        var n = 0;
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(result);
        while (e.MoveNext()) n++;
        Assert.True(n <= 255, $"got {n} code points");
    }
}
