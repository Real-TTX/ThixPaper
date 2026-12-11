using Avalonia.Controls;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// The blocked contents of the open library ("Löschen und sperren"; <c>.thixpaper/blocklist.json</c>, or MatPaper's blocklist for an administrator): Freigeben lets
/// the same file come in again.
/// </summary>
public sealed class BlocklistPage : UserControl
{
    private readonly PageFrame _frame = new("Gesperrte Inhalte", "Gelöschte und gesperrte Dokumente: dieselbe Datei wird nicht wieder aufgenommen – weder beim Hinzufügen noch aus einem überwachten Ordner oder vom Scanner.");
    private readonly EntryList<BlockedEntry> _list;
    private readonly Button _release = Ui.Button("restore", "Freigeben", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private IReadOnlyList<BlockedEntry> _entries = [];

    public BlocklistPage()
    {
        _list = new EntryList<BlockedEntry>("Gesperrte suchen", "Gesperrte Inhalte", () => _entries,
            (entry, search) => EntryList<BlockedEntry>.Has(entry.Name, search) || EntryList<BlockedEntry>.Has(entry.OriginalFileName ?? "", search), entry => entry.Id);
        _list.Table
            .AddColumn("Dokument", "3*", entry => DataTable<BlockedEntry>.TextCell(entry.Name, isStrong: true))
            .AddColumn("Datei", "3*", entry => DataTable<BlockedEntry>.TextCell(entry.OriginalFileName ?? "", "Mat.TextMuted"))
            .AddColumn("Gesperrt von", "160", entry => DataTable<BlockedEntry>.TextCell(entry.BlockedBy ?? ""))
            .AddColumn("Gesperrt", "150", entry => DataTable<BlockedEntry>.TextCell(Formats.When(entry.BlockedDate)));
        _list.Table.EmptyText = "Nichts ist gesperrt.";
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _release.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is not { } entry ||
                !await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{entry.Name}“ freigeben?", "Dieselbe Datei wird danach wieder aufgenommen, wenn sie hinzugefügt wird.", "Freigeben"))
            {
                return;
            }

            try
            {
                await DocumentService.ReleaseBlockedAsync([entry]);
                _frame.Message.Show($"„{entry.Name}“ ist freigegeben.", InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }

            await RefreshAsync();
        };
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _release, _back } }, _list.Pager);
        Content = _frame;
    }

    internal EntryList<BlockedEntry> List => _list;

    internal Button ReleaseButton => _release;

    public async Task RefreshAsync()
    {
        _frame.Message.Hide();
        try
        {
            _entries = await DocumentService.ListBlockedAsync();
        }
        catch (BusinessException exception)
        {
            _entries = [];
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }

        _list.Refresh();
        UpdateActions();
        if (DocumentService.CanBlock && !DocumentService.CanManageBlocklist)
        {
            _frame.Message.Show("Die gesperrten Inhalte des MatPaper-Servers verwaltet ein Administrator (System → Sperrliste) – du siehst sie hier nicht.", InfoSeverity.Info);
        }
    }

    private void UpdateActions() => _release.IsEnabled = LibraryService.CanWrite && DocumentService.CanManageBlocklist && _list.Table.SelectedItem is not null;
}
