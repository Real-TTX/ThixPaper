using Avalonia.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// The questions before deleting documents, the same on the list and the document page: into the trash of the library (a folder library), deleted in MatPaper
/// (it keeps its own bin), or deleted and blocked – the same content never comes in again until it is released.
/// </summary>
internal static class DeleteQuestions
{
    public static Task<bool> AskTrashAsync(Control owner, string what, bool many) => DocumentService.HasTrash && !DocumentService.CanEmptyTrash
        ? ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"{what} in den Papierkorb legen?",
            "Der MatPaper-Server legt " + (many ? "sie" : "es") + " in seinen Papierkorb; unter Papierkorb " + (many ? "lassen sie sich" : "lässt es sich") +
            " jederzeit wiederherstellen.", "In den Papierkorb", isDestructive: true)
        : DocumentService.HasTrash
        ? ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"{what} in den Papierkorb legen?",
            (many ? "Die Dateien kommen" : "Die Datei kommt") + " mit ihren Angaben in den Papierkorb der Bibliothek – auf allen Computern. Bis er geleert wird, " +
            (many ? "lassen sie sich" : "lässt sie sich") + " wiederherstellen.", "In den Papierkorb", isDestructive: true)
        : ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"{what} löschen?",
            "Der MatPaper-Server legt " + (many ? "sie" : "es") + " in seinen Papierkorb; wiederherstellen lässt sich das dort im Browser.", "Löschen", isDestructive: true);

    public static Task<bool> AskBlockAsync(Control owner, string what) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"{what} löschen und sperren?",
        DocumentService.HasTrash && !DocumentService.CanEmptyTrash
            ? "Der MatPaper-Server legt es in seinen Papierkorb und sperrt den Inhalt: ein Import oder eine Suche im Speicherort nimmt dieselbe Datei nicht wieder auf, bis ein " +
              "Administrator sie auf dem MatPaper-Server freigibt."
            : (DocumentService.HasTrash ? "Gelöscht wird in den Papierkorb. " : "") +
              "Derselbe Inhalt wird danach nie wieder aufgenommen – weder beim Hinzufügen noch aus einem überwachten Ordner oder vom Scanner –, bis du ihn unter " +
              "Papierkorb → Gesperrte Inhalte freigibst.", "Löschen und sperren", isDestructive: true);
}
