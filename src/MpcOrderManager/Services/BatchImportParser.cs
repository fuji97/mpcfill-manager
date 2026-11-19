using System.Text;
using System.Text.RegularExpressions;

namespace MpcOrderManager.Services;

/// <summary>
/// One decklist-style line or CSV row awaiting search resolution. <c>SetCode</c> and
/// <c>CollectorNumber</c> come from a trailing " (SET) NUMBER" on a text line, as written, or from
/// a deck site; <c>ScryfallId</c> is a Scryfall printing id a deck site supplied directly.
/// </summary>
public sealed record PendingImportLine(
    int Quantity,
    string FrontQuery,
    string? FrontId,
    string? BackQuery,
    string? BackId,
    string CardType,
    int SourceLineNumber,
    string? SetCode = null,
    string? CollectorNumber = null,
    string? ScryfallId = null);

public sealed record BatchParseResult(
    IReadOnlyList<PendingImportLine> Lines,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Parses pasted text or CSV into <see cref="PendingImportLine"/>s, mirroring mpc-autofill's own
/// "New Order" text syntax (quantity prefix, optional card-type prefix) and its 5-column CSV
/// shape (Quantity, Front Query, Front Image ID, Back Query, Back Image ID). Text mode also
/// accepts Moxfield/MTGA-style deck exports: section headers, " (SET) NUMBER" and *F*/*E*
/// markers never reach the search text. Pure and UI-free so it's testable without touching the network.
/// </summary>
public static class BatchImportParser
{
    public static readonly int MaxQuantityPerLine = BracketCalculator.ProjectMaxSize;
    private static readonly Regex TextLinePattern = new(
        @"^(?:([0-9]+)\s*[xX]?\s+)?(?:(card|token|cardback):\s*)?(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Deck-site/MTGA section headers, e.g. "Deck", "SIDEBOARD:", "Sideboard (15)".</summary>
    private static readonly Regex SectionHeaderPattern = new(
        @"^(commander|companion|deck|main|mainboard|sideboard|maybeboard|considering|tokens)\s*:?\s*(?:\([0-9]+\))?\s*:?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Cards under these headers are not imported, matching Moxfield URL import.</summary>
    private static readonly HashSet<string> SkippedSections =
        new(["sideboard", "maybeboard", "considering", "tokens"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Moxfield's trailing foil / etched marker.</summary>
    private static readonly Regex FinishMarkerPattern = new(
        @"\s+\*[FE]\*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Trailing " (SET) NUMBER", e.g. "Sol Ring (C21) 263" or "(PLST) C21-263".</summary>
    private static readonly Regex PrintingPattern = new(
        @"\s+\(([A-Za-z0-9]{2,8})\)\s+(\S+)$", RegexOptions.Compiled);

    public static BatchParseResult ParseText(string text)
    {
        var lines = new List<PendingImportLine>();
        var warnings = new List<string>();
        var runningTotal = 0;
        var capped = false;
        var skippingSection = false;

        // Trim() keeps U+FEFF (not whitespace), which would break the first line's quantity.
        var rawLines = text.TrimStart('\uFEFF').Split('\n');
        for (var i = 0; i < rawLines.Length; i++)
        {
            var lineNumber = i + 1;
            var line = rawLines[i].TrimEnd('\r').Trim();

            if (line.Length == 0)
            {
                continue;
            }

            if (capped)
            {
                continue;
            }

            var header = SectionHeaderPattern.Match(line);
            if (header.Success)
            {
                skippingSection = SkippedSections.Contains(header.Groups[1].Value);
                continue;
            }

            if (skippingSection)
            {
                continue;
            }

            var match = TextLinePattern.Match(line);
            if (!match.Success)
            {
                warnings.Add($"Line {lineNumber}: could not parse \"{line}\" — skipped.");
                continue;
            }

            var quantity = 1;
            if (match.Groups[1].Success && (!int.TryParse(match.Groups[1].Value, out quantity) || quantity <= 0))
            {
                warnings.Add($"Line {lineNumber}: invalid quantity \"{match.Groups[1].Value}\" — skipped.");
                continue;
            }
            if (quantity > MaxQuantityPerLine)
            {
                warnings.Add($"Line {lineNumber}: quantity exceeds the {MaxQuantityPerLine}-card project maximum — skipped.");
                continue;
            }
            if (quantity <= 0)
            {
                quantity = 1;
            }

            var cardType = match.Groups[2].Success ? match.Groups[2].Value.ToUpperInvariant() : "CARD";
            var query = FinishMarkerPattern.Replace(match.Groups[3].Value.Trim(), string.Empty);
            string? setCode = null;
            string? collectorNumber = null;
            var printing = PrintingPattern.Match(query);
            if (printing.Success)
            {
                setCode = printing.Groups[1].Value;
                collectorNumber = printing.Groups[2].Value;
                query = query[..printing.Index];
            }

            if (query.Length == 0)
            {
                warnings.Add($"Line {lineNumber}: no card name found — skipped.");
                continue;
            }

            if (runningTotal + quantity > BracketCalculator.ProjectMaxSize)
            {
                warnings.Add(
                    $"Line {lineNumber} and beyond dropped: importing would exceed the "
                    + $"{BracketCalculator.ProjectMaxSize}-card project maximum.");
                capped = true;
                continue;
            }

            runningTotal += quantity;
            lines.Add(new PendingImportLine(
                quantity, query, null, null, null, cardType, lineNumber, setCode, collectorNumber));
        }

        return new BatchParseResult(lines, warnings);
    }

    public static BatchParseResult ParseCsv(string csv)
    {
        var lines = new List<PendingImportLine>();
        var warnings = new List<string>();
        var runningTotal = 0;
        var capped = false;

        var rows = SplitCsvRows(csv);
        var firstDataRowIndex = 0;
        if (rows.Count > 0 && rows[0].Count > 0
            && string.Equals(rows[0][0].Trim(), "Quantity", StringComparison.OrdinalIgnoreCase))
        {
            firstDataRowIndex = 1;
        }

        for (var i = firstDataRowIndex; i < rows.Count; i++)
        {
            var lineNumber = i + 1;
            var row = rows[i];

            if (row.Count == 1 && row[0].Trim().Length == 0)
            {
                continue;
            }

            if (capped)
            {
                continue;
            }

            if (row.Count != 5)
            {
                warnings.Add($"Line {lineNumber}: expected 5 columns, found {row.Count} — skipped.");
                continue;
            }

            var quantityText = row[0].Trim();
            var frontQuery = row[1].Trim();
            var frontId = row[2].Trim();
            var backQuery = row[3].Trim();
            var backId = row[4].Trim();

            int quantity;
            if (quantityText.Length == 0)
            {
                quantity = 1;
            }
            else if (!int.TryParse(quantityText, out quantity) || quantity <= 0)
            {
                warnings.Add($"Line {lineNumber}: invalid quantity \"{quantityText}\" — skipped.");
                continue;
            }

            if (quantity > MaxQuantityPerLine)
            {
                warnings.Add($"Line {lineNumber}: quantity exceeds the {MaxQuantityPerLine}-card project maximum — skipped.");
                continue;
            }

            if (frontQuery.Length == 0 && frontId.Length == 0)
            {
                warnings.Add($"Line {lineNumber}: no front query or front image id — skipped.");
                continue;
            }

            if (runningTotal + quantity > BracketCalculator.ProjectMaxSize)
            {
                warnings.Add(
                    $"Line {lineNumber} and beyond dropped: importing would exceed the "
                    + $"{BracketCalculator.ProjectMaxSize}-card project maximum.");
                capped = true;
                continue;
            }

            runningTotal += quantity;
            lines.Add(new PendingImportLine(
                quantity,
                frontQuery,
                frontId.Length == 0 ? null : frontId,
                backQuery.Length == 0 ? null : backQuery,
                backId.Length == 0 ? null : backId,
                "CARD",
                lineNumber));
        }

        return new BatchParseResult(lines, warnings);
    }

    /// <summary>Minimal RFC4180 splitter: comma-separated, "..." quoting, "" escape within quotes.</summary>
    private static List<List<string>> SplitCsvRows(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var i = 0;

        while (i < csv.Length)
        {
            var c = csv[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }

                    inQuotes = false;
                    i++;
                    continue;
                }

                field.Append(c);
                i++;
                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    i++;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    i++;
                    break;
                case '\r':
                    i++;
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    i++;
                    break;
                default:
                    field.Append(c);
                    i++;
                    break;
            }
        }

        row.Add(field.ToString());
        rows.Add(row);

        return rows;
    }
}
