using System.Globalization;
using System.Text;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Files;

/// <summary>
/// Where a filed document lies – a port of MatPaper's <c>DocumentStorageService.BuildRelativePath</c> (German words for missing values), so both programs file a
/// document under the same path. Tokens: <c>{Correspondent} {Year} {Month} {DocumentType} {Date} {Title} {Ext} {Asn} {Id} {Token}</c>.
/// </summary>
public static class PathTemplate
{
    public const string NoCorrespondent = "Unsortiert";
    public const string NoType = "Ohne Typ";
    public const string NoTitle = "Ohne Titel";

    public static readonly string[] Tokens = ["{Correspondent}", "{Year}", "{Month}", "{DocumentType}", "{Date}", "{Title}", "{Ext}", "{Asn}", "{Id}", "{Token}"];

    private static readonly char[] InvalidSegmentChars = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>The path of a document in the library (<c>/</c> between folders, no leading slash).</summary>
    public static string Build(string template, DocumentMeta meta, DateOnly date, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var title = string.IsNullOrWhiteSpace(meta.Title) ? Path.GetFileNameWithoutExtension(meta.OriginalFileName ?? fileName) : meta.Title;
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{Correspondent}"] = SanitizeTokenValue(string.IsNullOrWhiteSpace(meta.Correspondent) ? NoCorrespondent : meta.Correspondent),
            ["{Year}"] = date.ToString("yyyy", CultureInfo.InvariantCulture),
            ["{Month}"] = date.ToString("MM", CultureInfo.InvariantCulture),
            ["{DocumentType}"] = SanitizeTokenValue(string.IsNullOrWhiteSpace(meta.DocumentType) ? NoType : meta.DocumentType),
            ["{Date}"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["{Title}"] = SanitizeTokenValue(string.IsNullOrWhiteSpace(title) ? NoTitle : title),
            ["{Ext}"] = SanitizeTokenValue(extension),
            ["{Asn}"] = meta.ArchiveSerialNumber is { } number ? $"ASN{number:00000}" : "",
            ["{Id}"] = meta.Token is { } id ? id.ToString("N")[..8] : "",
            ["{Token}"] = meta.Token is { } whole ? whole.ToString("N") : "",
        };

        var text = string.IsNullOrWhiteSpace(template) ? "{Title}{Ext}" : template;
        foreach (var token in tokens)
        {
            text = text.Replace(token.Key, token.Value, StringComparison.OrdinalIgnoreCase);
        }

        var segments = text.Split('/', '\\').Select(SanitizeSegment).Where(segment => segment.Length > 0).ToList();
        if (segments.Count == 0)
        {
            segments.Add(SanitizeSegment(NoTitle + extension));
        }

        // a template without {Ext} still keeps the kind of the file
        if (!segments[^1].EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            segments[^1] += extension;
        }

        return string.Join('/', segments);
    }

    /// <summary>Whether a template is usable: no unknown token, not empty, no path out of the library.</summary>
    public static string? Problem(string template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return "Gib eine Ablagevorlage an, z. B. " + Library.DefaultPathTemplate;
        }

        if (template.Contains("..", StringComparison.Ordinal))
        {
            return "Die Vorlage darf nicht aus der Bibliothek hinausführen (..).";
        }

        var rest = template;
        foreach (var token in Tokens)
        {
            rest = rest.Replace(token, "", StringComparison.OrdinalIgnoreCase);
        }

        if (rest.IndexOf('{') is var open and >= 0)
        {
            var close = rest.IndexOf('}', open);
            var unknown = close > open ? rest[open..(close + 1)] : rest[open..];
            return $"Den Platzhalter {unknown} gibt es nicht. Möglich: {string.Join(" ", Tokens)}";
        }

        return null;
    }

    public static string SanitizeTokenValue(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '/' or '\\')
            {
                builder.Append(' ');
                continue;
            }

            if (char.IsControl(ch) || Array.IndexOf(InvalidSegmentChars, ch) >= 0)
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    public static string SanitizeSegment(string segment)
    {
        var builder = new StringBuilder(segment.Length);
        var previousWasWhitespace = false;
        foreach (var ch in segment)
        {
            if (ch is '/' or '\\' || char.IsControl(ch) || Array.IndexOf(InvalidSegmentChars, ch) >= 0)
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasWhitespace)
                {
                    builder.Append(' ');
                }

                previousWasWhitespace = true;
                continue;
            }

            builder.Append(ch);
            previousWasWhitespace = false;
        }

        return builder.ToString().Trim().Trim('.').Trim();
    }
}
