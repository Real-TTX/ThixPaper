using System.Text.Json.Nodes;
using ThixPaper.Core.Documents;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Tests;

/// <summary>The format of a library: MatPaper's metadata file, the path template, the analysis of a letter's text, the full-text query.</summary>
public sealed class FormatTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_metadata_file_is_matpapers_and_keeps_what_others_wrote()
    {
        var file = Path.Combine(_data.Folder, "Rechnung.pdf" + DocumentSidecar.Suffix);

        // what MatPaper writes (System.Text.Json of its DocumentSidecar), with a field ThixPaper does not know
        File.WriteAllText(file, """
            {
              "version": 1,
              "token": "1b4e28ba-2fa1-11d2-883f-0016d3cca427",
              "title": "Stromabrechnung 2025",
              "documentDate": "2025-03-14T00:00:00",
              "documentType": "Rechnung",
              "correspondent": "Stadtwerke",
              "project": null,
              "tags": ["Finanzamt", "Haushalt"],
              "reviewed": true,
              "contentHash": "9f2c",
              "archiveSerialNumber": 117,
              "grossAmount": 119.00,
              "netAmount": 100,
              "currency": "EUR",
              "dueDate": "2025-03-28T00:00:00",
              "sellerIban": "DE02120300000000202051",
              "writtenUtc": "2025-03-17T19:02:10Z",
              "generator": "MatPaper"
            }
            """);

        var (meta, hash) = DocumentSidecar.Read(file)!.Value;
        Assert.Equal("Stromabrechnung 2025", meta.Title);
        Assert.Equal(new DateOnly(2025, 3, 14), meta.Date);
        Assert.Equal("Stadtwerke", meta.Correspondent);
        Assert.Equal(["Finanzamt", "Haushalt"], meta.Tags);
        Assert.True(meta.Reviewed);
        Assert.Equal(117, meta.ArchiveSerialNumber);
        Assert.Equal(119.00m, meta.GrossAmount);
        Assert.Equal(new DateOnly(2025, 3, 28), meta.DueDate);
        Assert.Equal("9f2c", hash);

        DocumentSidecar.Write(file, meta with { Title = "Strom 2025", Tags = ["Steuer"] }, hash, "ThixPaper test");
        var written = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal("Strom 2025", (string?)written["title"]);
        Assert.Equal("DE02120300000000202051", (string?)written["sellerIban"]);
        Assert.Equal("2025-03-14T00:00:00", (string?)written["documentDate"]);
        Assert.Equal("ThixPaper test", (string?)written["generator"]);
        Assert.Equal(1, (int?)written["version"]);
        Assert.Equal("1b4e28ba-2fa1-11d2-883f-0016d3cca427", (string?)written["token"]);
    }

    [Fact]
    public void A_broken_metadata_file_reads_as_none()
    {
        var file = Path.Combine(_data.Folder, "kaputt.pdf" + DocumentSidecar.Suffix);
        File.WriteAllText(file, "{ nicht json");
        Assert.Null(DocumentSidecar.Read(file));
        Assert.Null(DocumentSidecar.Read(Path.Combine(_data.Folder, "fehlt.json")));
    }

    [Fact]
    public void The_template_files_like_matpaper()
    {
        var meta = new DocumentMeta { Title = "Strom: Abrechnung/2025?", Correspondent = "Stadtwerke", DocumentType = "Rechnung" };
        Assert.Equal("Stadtwerke/2025/Rechnung/2025-03-14 Strom Abrechnung 2025.pdf",
            PathTemplate.Build(Library.DefaultPathTemplate, meta, new DateOnly(2025, 3, 14), "scan.PDF"));

        // what is missing gets MatPaper's German words; the file keeps its kind even without {Ext}
        Assert.Equal("Unsortiert/2025/Ohne Typ/2025-01-02 scan.pdf",
            PathTemplate.Build(Library.DefaultPathTemplate, new DocumentMeta(), new DateOnly(2025, 1, 2), "scan.pdf"));
        Assert.Equal("ASN00042 Vertrag.pdf", PathTemplate.Build("{Asn} {Title}", new DocumentMeta { Title = "Vertrag", ArchiveSerialNumber = 42 }, new DateOnly(2025, 1, 2), "x.pdf"));
        Assert.Null(PathTemplate.Problem(Library.DefaultPathTemplate));
        Assert.Contains("{Kunde}", PathTemplate.Problem("{Kunde}/{Title}"), StringComparison.Ordinal);
        Assert.NotNull(PathTemplate.Problem("../{Title}"));
    }

    [Fact]
    public void The_analysis_finds_date_correspondent_type_amount_and_number()
    {
        var catalog = new List<CatalogEntry>
        {
            new() { Kind = CatalogKind.Correspondent, Name = "Telefonica Nord", MatchPattern = "Telefonica, TN-" },
            new() { Kind = CatalogKind.Correspondent, Name = "Stadtwerke Lindenau" },
            new() { Kind = CatalogKind.DocumentType, Name = "Rechnung" },
            new() { Kind = CatalogKind.DocumentType, Name = "Mahnung" },
        };
        var text = "Telefonica Nord GmbH\nRechnung Mobilfunk\nRechnungsdatum 05.12.2026\nRechnungsnummer: TN-2026-130977\nNetto 25,20 EUR\nGesamtbetrag 1.029,99 EUR";
        var suggestion = DocumentAnalyzer.Suggest(text, "Scan_20261205_0001.pdf", catalog, new DateOnly(2026, 12, 5));
        Assert.Equal(new DateOnly(2026, 12, 5), suggestion.Date);
        Assert.Equal("Telefonica Nord", suggestion.Correspondent);
        Assert.Equal("Rechnung", suggestion.DocumentType);
        Assert.Equal(1029.99m, suggestion.GrossAmount);
        Assert.Equal("EUR", suggestion.Currency);
        Assert.Equal("TN-2026-130977", suggestion.InvoiceNumber);
        Assert.Equal("Rechnung Telefonica Nord", suggestion.Title);

        Assert.Equal(new DateOnly(2026, 3, 1), DocumentAnalyzer.FindDate("Lindenau, 1. März 2026", new DateOnly(2026, 12, 5)));
        Assert.Null(DocumentAnalyzer.FindDate("Gültig bis 01.01.2099", new DateOnly(2026, 12, 5)));
        Assert.Equal("Mahnung", DocumentAnalyzer.FindType("Mahnung zu unserer Rechnung", catalog.Where(entry => entry.Kind == CatalogKind.DocumentType)));
        Assert.Equal("Beitragsrechnung Hausrat 2027", DocumentAnalyzer.SuggestTitle("Beitragsrechnung Hausrat 2027.pdf", "Rechnung", null));
        Assert.Equal(1234.56m, DocumentAnalyzer.ParseAmount("1.234,56"));
        Assert.Equal(1234.56m, DocumentAnalyzer.ParseAmount("1,234.56"));
    }

    [Fact]
    public void The_search_takes_every_word_as_the_start_of_a_word()
    {
        Assert.Equal("\"strom\"* AND \"2025\"*", DocumentIndex.MatchExpression("strom 2025"));
        Assert.Equal("\"Müller\"*", DocumentIndex.MatchExpression("\"Müller\" -"));
        Assert.Null(DocumentIndex.MatchExpression(" - "));
    }

    [Fact]
    public async Task A_sample_letter_has_a_text_layer_and_one_page()
    {
        var sample = Core.Business.SampleDocuments.All[0];
        var content = await DocumentReader.ReadPdfAsync(Core.Business.SampleDocuments.WritePdf(sample), CancellationToken.None);
        Assert.Equal(1, content.PageCount);
        Assert.Contains("Gesamtbetrag 1.424,50 EUR", content.Text, StringComparison.Ordinal);
        Assert.False(content.FromOcr);
    }

    [Fact]
    public void Pdfium_draws_a_page()
    {
        var pdf = Core.Business.SampleDocuments.WritePdf(Core.Business.SampleDocuments.All[2]);
        var page = PdfRenderer.Render(pdf, 0, 300);
        Assert.Equal(300, page.Width);
        Assert.InRange(page.Height, 420, 426); // A4
        Assert.Equal(300 * page.Height * 4, page.Bgra.Length);

        // the coloured band at the top is not white, the paper below is
        Assert.NotEqual(255, page.Bgra[(10 * 300 + 150) * 4 + 1]);
        Assert.Equal(255, page.Bgra[(300 * 300 + 280) * 4]);
        Assert.Single(PdfRenderer.PageSizes(pdf));
    }

    [Fact]
    public async Task A_scan_without_text_is_read_by_the_text_recognition_of_this_computer()
    {
        TextRecognition.IsDisabledForTests = false;
        try
        {
            // Windows and macOS always bring a recognition of their own (Windows: with a language pack of the profile)
            Assert.True(TextRecognition.IsAvailable || !(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()), TextRecognition.Description);
            if (!TextRecognition.IsAvailable)
            {
                return; // Linux without Tesseract
            }

            // a page drawn into a picture: what a scanner delivers, no text layer
            var page = PdfRenderer.Render(Core.Business.SampleDocuments.WritePdf(Core.Business.SampleDocuments.All[0]), 0, 1800);
            var scan = Path.Combine(_data.Folder, "scan.png");
            await File.WriteAllBytesAsync(scan, DocumentReader.EncodePng(page));

            var content = await DocumentReader.ReadAsync(scan, CancellationToken.None);
            Assert.True(content.FromOcr);
            Assert.Contains("Gesamtbetrag", content.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1424.50m, DocumentAnalyzer.FindAmount(content.Text).Gross);
        }
        finally
        {
            TextRecognition.IsDisabledForTests = true;
        }
    }
}
