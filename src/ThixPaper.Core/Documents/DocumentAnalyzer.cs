using System.Globalization;
using System.Text.RegularExpressions;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Documents;

/// <summary>
/// Suggestions for a new document from its text, like MatPaper's analysis: the date (the first plausible date of the text), the correspondent (the words of its
/// <see cref="CatalogEntry.MatchPattern"/> or its name), the document type (its words or the usual words of a German letter), the amount to pay and the invoice
/// number. The person confirms them in the inbox; nothing is a fact before that.
/// </summary>
public static partial class DocumentAnalyzer
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Words that make a document type, when the library has a type of that name (MatPaper's default types).</summary>
    private static readonly (string Type, string[] Words)[] TypeWords =
    [
        ("Mahnung", ["Mahnung", "Zahlungserinnerung"]),
        ("Gutschrift", ["Gutschrift"]),
        ("Rechnung", ["Rechnung", "Rechnungsnummer", "Invoice"]),
        ("Angebot", ["Angebot", "Kostenvoranschlag"]),
        ("Auftragsbestätigung", ["Auftragsbestätigung"]),
        ("Lieferschein", ["Lieferschein"]),
        ("Kontoauszug", ["Kontoauszug"]),
        ("Bescheid", ["Bescheid"]),
        ("Vertrag", ["Vertrag", "Vereinbarung"]),
        ("Quittung", ["Quittung", "Kassenbon", "Beleg-Nr"]),
    ];

    /// <summary>MatPaper's document types, which a new library starts with.</summary>
    public static readonly string[] DefaultTypes =
        ["Rechnung", "Angebot", "Anfrage", "Auftragsbestätigung", "Lieferschein", "Vertrag", "Mahnung", "Kontoauszug", "Bescheid", "Sonstiges"];

    public static DocumentSuggestion Suggest(string text, string fileName, IReadOnlyList<CatalogEntry> catalog, DateOnly today)
    {
        var correspondent = FindCorrespondent(text, catalog.Where(entry => entry.Kind == CatalogKind.Correspondent));
        var type = FindType(text, catalog.Where(entry => entry.Kind == CatalogKind.DocumentType));
        var (gross, currency) = FindAmount(text);
        return new DocumentSuggestion
        {
            Date = FindDate(text, today),
            Correspondent = correspondent,
            DocumentType = type,
            GrossAmount = gross,
            Currency = currency,
            InvoiceNumber = FindInvoiceNumber(text),
            Title = SuggestTitle(fileName, type, correspondent),
        };
    }

    /// <summary>The first date of the text that is plausible for a letter: after 1990 and not more than a year ahead.</summary>
    public static DateOnly? FindDate(string text, DateOnly today)
    {
        var candidates = new List<(int Index, DateOnly Date)>();
        foreach (Match match in NumericDate().Matches(text))
        {
            var year = int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
            year = year < 100 ? 2000 + year : year;
            if (TryDate(year, int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture)) is { } date)
            {
                candidates.Add((match.Index, date));
            }
        }

        foreach (Match match in IsoDate().Matches(text))
        {
            if (TryDate(int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture)) is { } date)
            {
                candidates.Add((match.Index, date));
            }
        }

        foreach (Match match in WordDate().Matches(text))
        {
            var month = Array.FindIndex(German.DateTimeFormat.MonthNames, name => name.Length > 0 && name.Equals(match.Groups["m"].Value, StringComparison.OrdinalIgnoreCase)) + 1;
            if (month > 0 && TryDate(int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture), month, int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture)) is { } date)
            {
                candidates.Add((match.Index, date));
            }
        }

        return candidates
            .Where(candidate => candidate.Date.Year >= 1990 && candidate.Date <= today.AddYears(1))
            .OrderBy(candidate => candidate.Index)
            .Select(candidate => (DateOnly?)candidate.Date)
            .FirstOrDefault();
    }

    /// <summary>The correspondent whose words come first in the text (a longer name wins at the same place).</summary>
    public static string? FindCorrespondent(string text, IEnumerable<CatalogEntry> correspondents)
    {
        (int Index, int Length, string Name)? best = null;
        foreach (var entry in correspondents)
        {
            var words = (entry.MatchPattern.Length > 0 ? entry.MatchPattern : entry.Name)
                .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(word => word.Length >= 2);
            foreach (var word in words)
            {
                var match = Regex.Match(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
                if (match.Success && (best is null || match.Index < best.Value.Index || (match.Index == best.Value.Index && word.Length > best.Value.Length)))
                {
                    best = (match.Index, word.Length, entry.Name);
                }
            }
        }

        return best?.Name;
    }

    /// <summary>The type of the library whose words come first in the first part of the text (the letter's head).</summary>
    public static string? FindType(string text, IEnumerable<CatalogEntry> types)
    {
        var known = types.ToList();
        var head = text.Length > 3000 ? text[..3000] : text;
        (int Index, string Name)? best = null;
        foreach (var entry in known)
        {
            var words = entry.MatchPattern.Length > 0
                ? entry.MatchPattern.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : TypeWords.FirstOrDefault(pair => pair.Type.Equals(entry.Name, StringComparison.CurrentCultureIgnoreCase)).Words ?? [entry.Name];
            foreach (var word in words)
            {
                var match = Regex.Match(head, $@"(?<!\p{{L}}){Regex.Escape(word)}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                if (match.Success && (best is null || match.Index < best.Value.Index))
                {
                    best = (match.Index, entry.Name);
                }
            }
        }

        return best?.Name;
    }

    /// <summary>The amount to pay: the line with "Gesamtbetrag", "Rechnungsbetrag", "zu zahlen", "Endbetrag", "Total" … (the last such line counts).</summary>
    public static (decimal? Gross, string? Currency) FindAmount(string text)
    {
        decimal? amount = null;
        string? currency = null;
        foreach (var line in text.Split('\n'))
        {
            if (!TotalWords().IsMatch(line))
            {
                continue;
            }

            var numbers = Amount().Matches(line);
            if (numbers.Count == 0)
            {
                continue;
            }

            var last = numbers[^1];
            if (ParseAmount(last.Groups["n"].Value) is { } value)
            {
                amount = value;
                currency = line.Contains('$') ? "USD" : line.Contains("CHF", StringComparison.Ordinal) ? "CHF" : "EUR";
            }
        }

        return (amount, currency);
    }

    public static string? FindInvoiceNumber(string text)
    {
        var match = InvoiceNumber().Match(text);
        return match.Success ? match.Groups["n"].Value.Trim().TrimEnd('.', ',') : null;
    }

    /// <summary>The file's name, unless it is a name a scanner or camera gave (<c>Scan_0012</c>, <c>IMG_2024…</c>): then type and correspondent.</summary>
    public static string SuggestTitle(string fileName, string? type, string? correspondent)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).Replace('_', ' ').Trim();
        if (!GenericName().IsMatch(name) && name.Length > 0)
        {
            return name;
        }

        var parts = new[] { type, correspondent }.Where(part => !string.IsNullOrWhiteSpace(part)).ToList();
        return parts.Count > 0 ? string.Join(" ", parts) : name;
    }

    /// <summary>A German or English amount (<c>1.234,56</c>, <c>1,234.56</c>, <c>119,00</c>).</summary>
    public static decimal? ParseAmount(string text)
    {
        var cleaned = text.Replace(" ", "", StringComparison.Ordinal).Replace("'", "", StringComparison.Ordinal);
        var comma = cleaned.LastIndexOf(',');
        var dot = cleaned.LastIndexOf('.');
        string normalized;
        if (comma > dot)
        {
            normalized = cleaned.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
        }
        else
        {
            normalized = cleaned.Replace(",", "", StringComparison.Ordinal);
        }

        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static DateOnly? TryDate(int year, int month, int day) =>
        month is >= 1 and <= 12 && year is >= 1900 and <= 2200 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : null;

    [GeneratedRegex(@"(?<!\d)(?<d>\d{1,2})\.\s?(?<m>\d{1,2})\.\s?(?<y>\d{4}|\d{2})(?!\d)")]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"(?<!\d)(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?!\d)")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"(?<!\d)(?<d>\d{1,2})\.?\s+(?<m>[A-Za-zÄÖÜäöü]+)\s+(?<y>\d{4})(?!\d)")]
    private static partial Regex WordDate();

    [GeneratedRegex(@"gesamtbetrag|rechnungsbetrag|zu\s+zahlen|zahlbetrag|endbetrag|gesamtsumme|bruttobetrag|summe\s+brutto|total|amount\s+due|betrag\s+brutto", RegexOptions.IgnoreCase)]
    private static partial Regex TotalWords();

    [GeneratedRegex(@"(?<n>-?\d{1,3}(?:[.\s']\d{3})*(?:,\d{2})|-?\d{1,3}(?:,\d{3})*(?:\.\d{2})|-?\d+[.,]\d{2})(?!\d)")]
    private static partial Regex Amount();

    [GeneratedRegex(@"(?:Rechnungs[-\s]?(?:nummer|nr\.?)|Rechnung\s+Nr\.?|Invoice\s+(?:No\.?|number))\s*:?\s*(?<n>[A-Za-z0-9][A-Za-z0-9\-/_.]{1,30})", RegexOptions.IgnoreCase)]
    private static partial Regex InvoiceNumber();

    [GeneratedRegex(@"^(scan|img|image|dok|doc|document|dokument|pdf|untitled|unbenannt|file|datei|\d+)[\s\-_]*[\d\s\-_.]*$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericName();
}
