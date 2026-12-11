using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Models;

namespace ThixPaper.Dialogs;

/// <summary>
/// "Durchsuchen" of a MatPaper form: the folders of the server, the shares of a host, the folders of a share or the folders of a mailbox, as MatPaper lists
/// them (its browse endpoint, fed by <c>load</c> with the path below which to list). A folder with folders opens with a double click or "Öffnen";
/// "Übernehmen" takes the chosen entry (or, with none chosen, the folder shown).
/// </summary>
internal sealed class BrowseDialog : MatWindow
{
    private readonly Func<string?, Task<MatPaperBrowseResult>> _load;
    private readonly ListBox _list = new() { Height = 320 };
    private readonly TextBlock _where = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _up = new() { Content = new IconLabel { Icon = "arrow-up", Text = "Nach oben" } };
    private readonly Stack<string?> _parents = new();
    private string? _path;
    private string? _chosen;

    private BrowseDialog(string title, Func<string?, Task<MatPaperBrowseResult>> load, string? start)
    {
        _load = load;
        _path = string.IsNullOrWhiteSpace(start) ? null : start;
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _list.Themed("MatList");
        AutomationProperties.SetName(_list, title);
        _list.ItemTemplate = new FuncDataTemplate<MatPaperBrowseEntry>((entry, _) => entry is null ? new Panel() : Row(entry), supportsRecycling: false);
        _list.DoubleTapped += async (_, _) =>
        {
            if (_list.SelectedItem is MatPaperBrowseEntry { HasChildren: true } entry)
            {
                await OpenAsync(entry);
            }
            else
            {
                Confirm();
            }
        };
        _where.Themed("MatText.Muted");
        _problem.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        var open = new Button { Content = new IconLabel { Icon = "folder-open", Text = "Öffnen" } };
        open.Click += async (_, _) =>
        {
            if (_list.SelectedItem is MatPaperBrowseEntry { HasChildren: true } entry)
            {
                await OpenAsync(entry);
            }
        };
        _up.Click += async (_, _) =>
        {
            if (_parents.Count > 0)
            {
                _path = _parents.Pop();
                await ShowAsync();
            }
        };
        var confirm = new Button { Content = new IconLabel { Icon = "check", Text = "Übernehmen" }, IsDefault = true }.Themed("MatButton.Primary");
        confirm.Click += (_, _) => Confirm();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = "Abbrechen" }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        var listCard = new Border { Child = _list, Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 12) }.Themed("MatCard");
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, _where, listCard, _problem, new ActionBar { Margin = new Thickness(0, 6, 0, 0), Children = { confirm, open, _up, cancel } } } };
        Opened += async (_, _) => await ShowAsync();
    }

    /// <summary>Tests answer instead of the dialog (title → the path; null: cancelled).</summary>
    internal static Func<string, string?>? AnswerForTests { get; set; }

    /// <summary>The path chosen, or null when cancelled.</summary>
    public static async Task<string?> PickAsync(Control owner, string title, Func<string?, Task<MatPaperBrowseResult>> load, string? start = null)
    {
        if (AnswerForTests is { } answer)
        {
            return answer(title);
        }

        if (TopLevel.GetTopLevel(owner) is not Window window)
        {
            return null;
        }

        var dialog = new BrowseDialog(title, load, start);
        await dialog.ShowDialog(window);
        return dialog._chosen;
    }

    private async Task OpenAsync(MatPaperBrowseEntry entry)
    {
        _parents.Push(_path);
        _path = entry.Path;
        await ShowAsync();
    }

    private async Task ShowAsync()
    {
        _where.Text = string.IsNullOrEmpty(_path) ? "Oberste Ebene" : _path;
        _up.IsEnabled = _parents.Count > 0;
        _problem.IsVisible = false;
        try
        {
            var result = await _load(_path);
            _list.ItemsSource = result.Entries;
            if (!result.Ok)
            {
                _problem.Text = result.Error ?? "Der MatPaper-Server erreicht die Quelle nicht.";
                _problem.IsVisible = true;
            }
            else if (result.Entries.Count == 0)
            {
                _problem.Text = "Hier gibt es keine weiteren Ordner.";
                _problem.IsVisible = true;
            }
        }
        catch (BusinessException exception)
        {
            _list.ItemsSource = Array.Empty<MatPaperBrowseEntry>();
            _problem.Text = exception.Message;
            _problem.IsVisible = true;
        }
    }

    private void Confirm()
    {
        _chosen = (_list.SelectedItem as MatPaperBrowseEntry)?.Path ?? _path;
        Close();
    }

    private static Control Row(MatPaperBrowseEntry entry)
    {
        var tile = Ui.IconTile(entry.HasChildren ? "folder" : "folder-open", 30, 15);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var count = entry.Count is > 0 ? $"{entry.Count} Einträge" : "";
        return new DockPanel
        {
            Margin = new Thickness(4, 2),
            Children =
            {
                Ui.Docked(tile, Dock.Left),
                Ui.Docked(new TextBlock { Text = count, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"), Dock.Right),
                new TextBlock { Text = entry.Name, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
    }
}
