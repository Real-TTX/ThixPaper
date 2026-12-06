using System.Globalization;
using ThixPaper.Core.Files;
using ThixPaper.Core.Models;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ThixPaper.Core.Business;

/// <summary>
/// A sample library of made-up letters (real PDFs with a text layer, written by PdfPig): filed documents with their <c>.matpaper.json</c> in the folders of the
/// template, a few waiting in the inbox without metadata, a catalog with correspondents, tags and projects and two saved searches. Tests, the self test and
/// the snapshots use it; nothing in it is real.
/// </summary>
public static class SampleDocuments
{
    public sealed record Sample(string Correspondent, string Type, string Title, DateOnly Date, string[] Tags, string? Project, decimal? Gross, string Body,
        bool Filed = true, string? FileName = null);

    public static readonly IReadOnlyList<Sample> All =
    [
        new("Stadtwerke Lindenau", "Rechnung", "Stromabrechnung 2025", new DateOnly(2026, 3, 14), ["Haushalt", "Steuer"], null, 1424.50m,
            "Jahresabrechnung Strom fuer den Zeitraum 01.01.2025 bis 31.12.2025\nVerbrauch: 3.412 kWh\nNettobetrag 1.197,06 EUR\nUmsatzsteuer 19 % 227,44 EUR\nGesamtbetrag 1.424,50 EUR\nZahlbar bis 28.03.2026"),
        new("Stadtwerke Lindenau", "Vertrag", "Stromvertrag Oekostrom Plus", new DateOnly(2024, 11, 2), ["Haushalt", "Vertraege"], null, null,
            "Vertragsbestaetigung Oekostrom Plus\nVertragsbeginn 01.01.2025\nLaufzeit 12 Monate, danach monatlich kuendbar."),
        new("Telefonica Nord", "Rechnung", "Mobilfunk Oktober", new DateOnly(2026, 10, 5), ["Haushalt"], null, 29.99m,
            "Rechnung Mobilfunk Oktober 2026\nRechnungsnummer: TN-2026-104455\nGrundgebuehr Tarif Smart 25,20 EUR\nGesamtbetrag 29,99 EUR"),
        new("Telefonica Nord", "Rechnung", "Mobilfunk November", new DateOnly(2026, 11, 5), ["Haushalt"], null, 29.99m,
            "Rechnung Mobilfunk November 2026\nRechnungsnummer: TN-2026-118021\nGesamtbetrag 29,99 EUR"),
        new("Finanzamt Lindenau", "Bescheid", "Einkommensteuerbescheid 2025", new DateOnly(2026, 8, 21), ["Steuer"], null, null,
            "Bescheid fuer 2025 ueber Einkommensteuer\nFestgesetzt werden 4.812,00 EUR.\nErstattung 612,00 EUR"),
        new("Hausrat Union", "Vertrag", "Hausratversicherung", new DateOnly(2023, 5, 1), ["Versicherung", "Vertraege"], null, null,
            "Versicherungsschein Hausrat\nVersicherungssumme 65.000 EUR\nBeitrag jaehrlich 118,40 EUR"),
        new("Malerbetrieb Kunz", "Angebot", "Angebot Wohnzimmer streichen", new DateOnly(2026, 9, 12), ["Renovierung"], "Renovierung 2026", 1860.00m,
            "Angebot Nr. 2026-77\nWohnzimmer und Flur streichen, Waende und Decken\nGesamtbetrag 1.860,00 EUR"),
        new("Malerbetrieb Kunz", "Rechnung", "Rechnung Wohnzimmer", new DateOnly(2026, 10, 30), ["Renovierung", "Steuer"], "Renovierung 2026", 1912.80m,
            "Rechnung Nr. 2026-0312\nLeistung: Wohnzimmer und Flur gestrichen\nArbeitskosten 1.320,00 EUR\nGesamtbetrag 1.912,80 EUR"),
        new("Baumarkt Ostend", "Quittung", "Farbe und Rollen", new DateOnly(2026, 10, 8), ["Renovierung"], "Renovierung 2026", 86.45m,
            "Kassenbon 4411\nWandfarbe weiss 10 l\nFarbrolle Set\nSumme brutto 86,45 EUR"),
        new("Sparkasse Lindenau", "Kontoauszug", "Kontoauszug Oktober", new DateOnly(2026, 10, 31), ["Bank"], null, null,
            "Kontoauszug 10/2026\nAlter Kontostand 3.218,11 EUR\nNeuer Kontostand 2.904,77 EUR"),
        new("Dr. Sommer", "Rechnung", "Zahnreinigung", new DateOnly(2026, 6, 18), ["Gesundheit", "Steuer"], null, 95.00m,
            "Privatrechnung nach GOZ\nProfessionelle Zahnreinigung\nRechnungsbetrag 95,00 EUR"),
        new("Hausverwaltung Kraemer", "Vertrag", "Mietvertrag Gartenstrasse", new DateOnly(2021, 2, 15), ["Wohnung", "Vertraege"], null, null,
            "Mietvertrag ueber die Wohnung Gartenstrasse 12, 2. OG links\nKaltmiete 780,00 EUR, Nebenkosten 210,00 EUR"),
        new("", "", "", new DateOnly(2026, 12, 5), [], null, null,
            "Telefonica Nord\nRechnung Mobilfunk Dezember 2026\nRechnungsdatum 05.12.2026\nRechnungsnummer: TN-2026-130977\nGesamtbetrag 29,99 EUR",
            Filed: false, FileName: "Scan_20261205_0001.pdf"),
        new("", "", "", new DateOnly(2026, 11, 11), [], null, null,
            "Malerbetrieb Kunz\nMahnung\nZu unserer Rechnung Nr. 2026-0312 vom 30.10.2026\nOffener Betrag zu zahlen 1.912,80 EUR",
            Filed: false, FileName: "Scan_20261205_0002.pdf"),
        new("", "", "", new DateOnly(2026, 11, 12), [], null, null,
            "Hausrat Union\nBeitragsrechnung 2027\nBeitrag jaehrlich 121,90 EUR\nGesamtbetrag 121,90 EUR\nfaellig am 01.01.2027",
            Filed: false, FileName: "Beitragsrechnung Hausrat 2027.pdf"),
    ];

    /// <summary>Writes the sample library into an empty folder (the folder library "Familienablage").</summary>
    public static void Create(string root, string generator = "ThixPaper")
    {
        Directory.CreateDirectory(root);
        var catalog = new LibraryCatalog();
        catalog.Correspondents.AddRange(All.Where(sample => sample.Correspondent.Length > 0).Select(sample => sample.Correspondent).Distinct()
            .Select(name => new CatalogFileEntry { Name = name }));
        catalog.Correspondents[catalog.Correspondents.FindIndex(entry => entry.Name == "Telefonica Nord")] = new CatalogFileEntry { Name = "Telefonica Nord", Match = "Telefonica, TN-" };
        catalog.DocumentTypes.AddRange(Documents.DocumentAnalyzer.DefaultTypes.Append("Quittung").Order().Select(name => new CatalogFileEntry { Name = name }));
        var colors = new Dictionary<string, string>
        {
            ["Steuer"] = "#c0392b", ["Haushalt"] = "#2e7d32", ["Vertraege"] = "#1565c0", ["Renovierung"] = "#ef6c00", ["Versicherung"] = "#6a1b9a",
            ["Bank"] = "#00838f", ["Gesundheit"] = "#ad1457", ["Wohnung"] = "#5d4037",
        };
        catalog.Tags.AddRange(colors.Select(pair => new CatalogFileEntry { Name = pair.Key, Color = pair.Value }));
        catalog.Projects.Add(new CatalogFileEntry { Name = "Renovierung 2026", Color = "#ef6c00", Notes = "Wohnzimmer und Flur" });

        LibraryFiles.WriteManifest(root, new LibraryManifest { Id = Guid.NewGuid(), Name = "Familienablage", CreateDate = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(1)), CreatedBy = generator });
        LibraryFiles.WriteCatalog(root, catalog);
        Directory.CreateDirectory(LibraryLayout.ToLocal(root, LibraryLayout.InboxFolder));

        var number = 0L;
        foreach (var sample in All)
        {
            var pdf = WritePdf(sample);
            if (!sample.Filed)
            {
                var inboxFile = LibraryLayout.ToLocal(root, LibraryLayout.Join(LibraryLayout.InboxFolder, sample.FileName!));
                File.WriteAllBytes(inboxFile, pdf);
                File.SetLastWriteTimeUtc(inboxFile, sample.Date.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc));
                File.SetCreationTimeUtc(inboxFile, sample.Date.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc));
                continue;
            }

            var meta = new DocumentMeta
            {
                Token = Guid.NewGuid(),
                Title = sample.Title,
                Date = sample.Date,
                Correspondent = sample.Correspondent,
                DocumentType = sample.Type,
                Project = sample.Project,
                Tags = sample.Tags,
                Reviewed = true,
                OriginalFileName = $"{sample.Title}.pdf",
                ArchiveSerialNumber = ++number,
                GrossAmount = sample.Gross,
                Currency = sample.Gross is null ? null : "EUR",
            };
            var path = PathTemplate.Build(Library.DefaultPathTemplate, meta, sample.Date, meta.OriginalFileName);
            var local = LibraryLayout.ToLocal(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllBytes(local, pdf);
            var added = sample.Date.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc).AddDays(1);
            File.SetLastWriteTimeUtc(local, added);
            File.SetCreationTimeUtc(local, added);
            DocumentSidecar.Write(DocumentSidecar.PathOf(local), meta, ContentHash.Of(pdf), generator);
        }

        foreach (var search in new[]
        {
            new SavedSearch { Id = Guid.Parse("7c1e4d1a-0000-4000-8000-000000000001"), Name = "Steuer 2026", Filter = new DocumentFilter { Tags = ["Steuer"], From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 12, 31) } },
            new SavedSearch { Id = Guid.Parse("7c1e4d1a-0000-4000-8000-000000000002"), Name = "Offene Rechnungen", Scope = DocumentScope.WithAmount, Filter = new DocumentFilter { DocumentType = "Rechnung" } },
        })
        {
            LibraryFiles.WriteSearch(root, search);
        }
    }

    /// <summary>
    /// Three tasks of this computer for the library (the snapshots): the scanner's folder watched, a daily backup onto the NAS and the documents for the tax
    /// adviser by hand – with a few runs before <see cref="Infrastructure.AppClock.Now"/>. The folders need not exist.
    /// </summary>
    internal static void CreateTasks(Guid libraryId, string scannerFolder, string backupFolder, string taxFolder)
    {
        var now = Infrastructure.AppClock.Now;
        var scanner = new LibraryTask
        {
            Id = Guid.Parse("5a3c0e10-0000-4000-8000-000000000001"), Name = "Scanner im Flur", Kind = LibraryTaskKind.Import, LibraryId = libraryId,
            Schedule = new TaskSchedule { Kind = ScheduleKind.Watch },
            Import = new ImportTaskSettings { Folder = scannerFolder, Pattern = "*.pdf", Tags = ["Scan"] },
            CreateDate = now.AddDays(-30), UpdateDate = now.AddDays(-30),
        };
        var backup = new LibraryTask
        {
            Id = Guid.Parse("5a3c0e10-0000-4000-8000-000000000002"), Name = "Sicherung auf die NAS", Kind = LibraryTaskKind.Export, LibraryId = libraryId,
            Schedule = new TaskSchedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) },
            Export = new ExportTaskSettings { TargetFolder = backupFolder, Selection = new ExportSelection { Scope = ExportScope.Reviewed }, PathTemplate = Library.DefaultPathTemplate },
            CreateDate = now.AddDays(-30), UpdateDate = now.AddDays(-30),
        };
        var tax = new LibraryTask
        {
            Id = Guid.Parse("5a3c0e10-0000-4000-8000-000000000003"), Name = "Für die Steuerberaterin", Kind = LibraryTaskKind.Export, LibraryId = libraryId,
            Schedule = new TaskSchedule { Kind = ScheduleKind.Manual },
            Export = new ExportTaskSettings
            {
                TargetFolder = taxFolder, Selection = new ExportSelection { SavedSearchId = Guid.Parse("7c1e4d1a-0000-4000-8000-000000000001") },
                PathTemplate = "{Year}/{Correspondent}/{Date} {Title}{Ext}", WithSidecar = false,
            },
            CreateDate = now.AddDays(-20), UpdateDate = now.AddDays(-20),
        };
        Infrastructure.TaskStore.UpdateTasks(_ => [scanner, backup, tax]);

        LibraryTaskRun Run(LibraryTask task, TimeSpan ago, TimeSpan took, TaskRunState state, int items, string summary, params string[] log) => new()
        {
            TaskId = task.Id, Started = now - ago, Finished = now - ago + took, State = state, Items = items, Summary = summary, Log = log,
        };

        foreach (var run in new[]
        {
            Run(scanner, TimeSpan.FromHours(5.2), TimeSpan.FromSeconds(4), TaskRunState.Success, 2, "2 Dokumente in den Eingang.",
                "Aufgenommen: Scan_20261205_0001.pdf → Eingang/Scan_20261205_0001.pdf", "Aufgenommen: Scan_20261205_0002.pdf → Eingang/Scan_20261205_0002.pdf",
                "2 Dateien nach „Importiert“ verschoben."),
            Run(scanner, TimeSpan.FromDays(23.1), TimeSpan.FromSeconds(3), TaskRunState.Success, 1, "1 Dokument in den Eingang · 1 hatte die Bibliothek schon.",
                "Aufgenommen: Beitragsrechnung Hausrat 2027.pdf → Eingang/Beitragsrechnung Hausrat 2027.pdf", "Schon in der Bibliothek: Scan_0815.pdf",
                "2 Dateien nach „Importiert“ verschoben."),
            Run(backup, TimeSpan.FromHours(12.53), TimeSpan.FromSeconds(41), TaskRunState.Success, 3, "3 Dokumente kopiert · 1 verschoben · 8 unverändert.",
                $"12 Dokumente nach {backupFolder}", "Kopiert: Malerbetrieb Kunz/2026/Rechnung/2026-10-30 Rechnung Wohnzimmer.pdf",
                "Kopiert: Telefonica Nord/2026/Rechnung/2026-11-05 Mobilfunk November.pdf", "Kopiert: Sparkasse Lindenau/2026/Kontoauszug/2026-10-31 Kontoauszug Oktober.pdf",
                "Verschoben: Unsortiert/2026/Ohne Typ/2026-10-08 Farbe.pdf → Baumarkt Ostend/2026/Quittung/2026-10-08 Farbe und Rollen.pdf", "8 Dokumente unverändert."),
            Run(backup, TimeSpan.FromHours(36.53), TimeSpan.FromSeconds(12), TaskRunState.Failed, 0, "Der Ordner ließ sich nicht anlegen: Die NAS antwortet nicht.",
                "Fehler: Der Ordner ließ sich nicht anlegen: Die NAS antwortet nicht."),
            Run(backup, TimeSpan.FromHours(60.53), TimeSpan.FromMinutes(2.3), TaskRunState.Success, 12, "12 Dokumente kopiert.", $"12 Dokumente nach {backupFolder}"),
            Run(tax, TimeSpan.FromDays(6.2), TimeSpan.FromSeconds(6), TaskRunState.Success, 4, "4 Dokumente kopiert.",
                $"4 Dokumente nach {taxFolder}", "Kopiert: 2026/Dr. Sommer/2026-06-18 Zahnreinigung.pdf"),
        })
        {
            Infrastructure.TaskStore.SaveRun(run);
        }
    }

    /// <summary>A one-page letter: a coloured band with the sender, the address field, the date, the subject and the body.</summary>
    public static byte[] WritePdf(Sample sample)
    {
        var builder = new PdfDocumentBuilder();
        var regular = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        var sender = sample.Correspondent.Length > 0 ? sample.Correspondent : sample.Body.Split('\n')[0];
        var hue = Math.Abs(sender.GetHashCode(StringComparison.Ordinal)) % 5;
        var (r, g, b) = hue switch { 0 => (38, 133, 56), 1 => (21, 101, 192), 2 => (192, 57, 43), 3 => (106, 27, 154), _ => (0, 131, 143) };
        page.SetTextAndFillColor((byte)r, (byte)g, (byte)b);
        page.DrawRectangle(new PdfPoint(0, 780), 595, 62, 0, fill: true);
        page.SetTextAndFillColor(255, 255, 255);
        page.AddText(Ascii(sender), 20, new PdfPoint(50, 805), bold);
        page.ResetColor();
        page.AddText("Herrn Max Mustermann", 11, new PdfPoint(50, 700), regular);
        page.AddText("Gartenstrasse 12", 11, new PdfPoint(50, 685), regular);
        page.AddText("12345 Lindenau", 11, new PdfPoint(50, 670), regular);
        page.AddText("Lindenau, " + sample.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), 11, new PdfPoint(400, 620), regular);
        var subject = sample.Title.Length > 0 ? sample.Title : sample.Body.Split('\n').Skip(1).FirstOrDefault() ?? "";
        page.AddText(Ascii(subject), 14, new PdfPoint(50, 580), bold);
        var y = 545.0;
        foreach (var line in sample.Body.Split('\n').Skip(sample.Title.Length > 0 ? 0 : 1))
        {
            page.AddText(Ascii(line), 11, new PdfPoint(50, y), regular);
            y -= 18;
        }

        page.AddText("Mit freundlichen Gruessen", 11, new PdfPoint(50, y - 30), regular);
        page.SetStrokeColor(200, 200, 200);
        page.DrawLine(new PdfPoint(50, 80), new PdfPoint(545, 80), 0.5);
        page.AddText(Ascii(sender) + " - Musterweg 1 - 12345 Lindenau", 8, new PdfPoint(50, 66), regular);
        return builder.Build();
    }

    /// <summary>The standard fonts of a PDF know only WinAnsi; the samples keep to plain letters.</summary>
    private static string Ascii(string text) =>
        text.Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("Ä", "Ae").Replace("Ö", "Oe").Replace("Ü", "Ue").Replace("ß", "ss");
}
