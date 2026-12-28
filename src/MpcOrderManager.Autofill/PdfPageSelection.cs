using System.Globalization;

namespace MpcOrderManager.Autofill;

/// <summary>A numbered preview page and its one-based physical sheet.</summary>
public readonly record struct PrintPdfPage(int Number, int Sheet, bool IsBack);

public static class PdfPageSelection
{
    public static IReadOnlyList<PrintPdfPage> GetPages(int cardCount, PrintPdfOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cardCount);
        var layout = PdfExporter.GetLayout(options);
        return GetPages(cardCount, options, layout.CardsPerSheet);
    }

    internal static IReadOnlyList<PrintPdfPage> GetPages(int cardCount, PrintPdfOptions options, int cardsPerSheet)
    {
        var sheetCount = options.TestSheet ? 1 : cardCount / cardsPerSheet + (cardCount % cardsPerSheet == 0 ? 0 : 1);
        var pages = new PrintPdfPage[sheetCount * (options.IncludeBacks ? 2 : 1)];
        var index = 0;
        for (var sheet = 1; sheet <= sheetCount; sheet++)
        {
            Add(sheet, isBack: false);
            if (options.Backs == PdfBackPlacement.Alternated)
                Add(sheet, isBack: true);
        }

        if (options.Backs == PdfBackPlacement.AtEnd)
        {
            for (var sheet = 1; sheet <= sheetCount; sheet++)
                Add(options.ReverseBackOrder ? sheetCount - sheet + 1 : sheet, isBack: true);
        }

        return pages;

        void Add(int sheet, bool isBack)
        {
            pages[index] = new PrintPdfPage(index + 1, sheet, isBack);
            index++;
        }
    }

    public static bool TryParse(string text, int pageCount, out int[] numbers)
    {
        numbers = [];
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var selected = new SortedSet<int>();
        foreach (var item in text.Split(','))
        {
            var term = item.AsSpan();
            var separator = term.IndexOfAny('-', '–');
            var first = separator < 0 ? term : term[..separator];
            if (!TryPage(first, out var start))
                return false;

            var end = start;
            if (separator >= 0 && (!TryPage(term[(separator + 1)..], out end) || end < start))
                return false;

            for (var number = start; number < end; number++)
                selected.Add(number);
            selected.Add(end);
        }

        numbers = selected.ToArray();
        return true;

        bool TryPage(ReadOnlySpan<char> value, out int number) =>
            int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number > 0 && number <= pageCount;
    }

    public static IReadOnlyList<int> MissingDuplexPages(IReadOnlyList<PrintPdfPage> pages, IReadOnlySet<int> selected)
    {
        var selectedSides = new HashSet<(int Sheet, bool IsBack)>();
        foreach (var page in pages)
        {
            if (selected.Contains(page.Number))
                selectedSides.Add((page.Sheet, page.IsBack));
        }

        return pages.Where(page => !selected.Contains(page.Number) && selectedSides.Contains((page.Sheet, !page.IsBack)))
            .Select(page => page.Number)
            .ToArray();
    }
}
