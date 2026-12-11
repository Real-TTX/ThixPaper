using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;

namespace ThixPaper.Controls;

/// <summary>
/// One entry of MatPaper chosen by its name (a storage location, a correspondent, a connection, a user, a group): the first line is "none" (its own words:
/// "Standard-Speicherort", "Keiner"); <see cref="Value"/> is the chosen entry with its id.
/// </summary>
public sealed class RefBox : ComboBox
{
    private readonly List<MatPaperRef?> _refs = [];

    public RefBox(string automationName, double minWidth = 240)
    {
        MinWidth = minWidth;
        AutomationProperties.SetName(this, automationName);
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    /// <summary>The entries (<paramref name="none"/> null: one of them must be chosen) with <paramref name="chosen"/> chosen; an id the list does not know is kept as "#id".</summary>
    public void Fill(IEnumerable<MatPaperRef> entries, MatPaperRef? chosen, string? none = "Keiner")
    {
        _refs.Clear();
        var names = new List<string>();
        if (none is not null)
        {
            _refs.Add(null);
            names.Add(none);
        }

        foreach (var entry in entries)
        {
            _refs.Add(entry);
            names.Add(entry.Name);
        }

        if (chosen is { Id: > 0 } known && _refs.All(entry => entry?.Id != known.Id))
        {
            _refs.Add(known);
            names.Add(known.Name.Length > 0 ? known.Name : $"#{known.Id}");
        }

        ItemsSource = names;
        var index = _refs.FindIndex(entry => entry?.Id == chosen?.Id && (chosen is not null || entry is null));
        SelectedIndex = index >= 0 ? index : names.Count > 0 ? 0 : -1;
    }

    public MatPaperRef? Value
    {
        get => SelectedIndex >= 0 && SelectedIndex < _refs.Count ? _refs[SelectedIndex] : null;
        set => SelectedIndex = Math.Max(0, _refs.FindIndex(entry => entry?.Id == value?.Id));
    }

    /// <summary>Chooses the entry of a name (tests).</summary>
    public void Choose(string name) => SelectedIndex = _refs.FindIndex(entry => entry?.Name == name);
}

/// <summary>The tags of MatPaper as switches side by side (several may be on).</summary>
public sealed class TagChecks : WrapPanel
{
    private readonly List<(MatPaperRef Tag, CheckBox Box)> _boxes = [];

    public TagChecks(string automationName) => AutomationProperties.SetName(this, automationName);

    public void Fill(IEnumerable<MatPaperRef> tags, IEnumerable<MatPaperRef> chosen)
    {
        var on = chosen.Select(tag => tag.Id).ToHashSet();
        _boxes.Clear();
        Children.Clear();
        foreach (var tag in tags)
        {
            var box = new CheckBox { Content = tag.Name, IsChecked = on.Contains(tag.Id), Margin = new Thickness(0, 0, 16, 4) };
            _boxes.Add((tag, box));
            Children.Add(box);
        }

        if (_boxes.Count == 0)
        {
            Children.Add(new TextBlock { Text = "Der MatPaper-Server hat noch keine Tags." }.Themed("MatText.Muted"));
        }
    }

    public List<MatPaperRef> Value => [.. _boxes.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.Tag)];
}

/// <summary>
/// A schedule of MatPaper: the five cron fields (in the time zone of the instance), a choice of the usual ones that fills them, and below in words what it
/// means and when it runs next (MatPaper's <c>nextRun</c> of the saved task). Empty: only on demand.
/// </summary>
public sealed class CronBox : StackPanel
{
    private static readonly (string Name, string Cron)[] Presets =
    [
        ("Vorlage wählen …", ""), ("Nur von Hand", ""), ("Alle 5 Minuten", "*/5 * * * *"), ("Alle 15 Minuten", "*/15 * * * *"), ("Stündlich", "0 * * * *"),
        ("Täglich um 03:00", "0 3 * * *"), ("Täglich um 08:00", "0 8 * * *"), ("Montags um 04:00", "0 4 * * 1"), ("Monatlich am 1. um 03:00", "0 3 1 * *"),
    ];

    private readonly TextBox _cron = new() { Width = 200, Watermark = "0 8 * * *" };
    private readonly ComboBox _presets = new() { MinWidth = 220, ItemsSource = Presets.Select(preset => preset.Name).ToList(), SelectedIndex = 0 };
    private readonly TextBlock _words = new() { Margin = new Thickness(0, 6, 0, 0) };
    private DateTimeOffset? _nextRun;
    private string _savedCron = "";

    public CronBox()
    {
        AutomationProperties.SetName(_cron, "Zeitplan (Cron)");
        AutomationProperties.SetName(_presets, "Zeitplan-Vorlage");
        _words.Themed("MatText.Muted");
        _presets.Margin = new Thickness(10, 0, 0, 0);
        _presets.SelectionChanged += (_, _) =>
        {
            if (_presets.SelectedIndex > 0)
            {
                _cron.Text = Presets[_presets.SelectedIndex].Cron;
                _presets.SelectedIndex = 0;
            }
        };
        _cron.TextChanged += (_, _) => Describe();
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _cron, _presets } });
        Children.Add(_words);
    }

    public TextBox Box => _cron;

    public string Cron
    {
        get => (_cron.Text ?? "").Trim();
        set => _cron.Text = value;
    }

    /// <summary>The schedule and the next run MatPaper worked out for it (null: new, off or only on demand).</summary>
    public void Show(string? cron, DateTimeOffset? nextRun)
    {
        _savedCron = (cron ?? "").Trim();
        _nextRun = nextRun;
        _cron.Text = _savedCron;
        Describe();
    }

    private void Describe()
    {
        var words = MatPaperTaskService.DescribeCron(Cron);
        var next = Cron == _savedCron && _nextRun is { } at ? $" · nächster Lauf: {Formats.When(at)}" : Cron.Length > 0 && Cron != _savedCron ? " · der nächste Lauf steht nach dem Speichern fest" : "";
        _words.Text = words + next + (Cron.Length > 0 ? " (Zeitzone des MatPaper-Servers)" : "");
    }
}
