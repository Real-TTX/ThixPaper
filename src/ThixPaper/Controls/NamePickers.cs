using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;

namespace ThixPaper.Controls;

/// <summary>
/// A name of the catalog (a correspondent, type, project) typed or chosen: the box suggests the names the library has while typing; a new name is taken as typed
/// (it is listed from then on). Several on one page work independently.
/// </summary>
public sealed class NameBox : AutoCompleteBox
{
    public NameBox(CatalogKind kind, string automationName)
    {
        Kind = kind;
        FilterMode = AutoCompleteFilterMode.ContainsOrdinal;
        MinimumPrefixLength = 0;
        IsTextCompletionEnabled = false;
        AutomationProperties.SetName(this, automationName);
        Watermark = "–";
        GotFocus += (_, _) =>
        {
            ItemsSource = CatalogService.List(Kind).Select(entry => entry.Name).ToList();
        };
    }

    public CatalogKind Kind { get; }

    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    /// <summary>The name typed (null: none).</summary>
    public string? Value
    {
        get => string.IsNullOrWhiteSpace(Text) ? null : Text.Trim();
        set => Text = value ?? "";
    }
}

/// <summary>
/// The tags of a document: each a chip with its colour and an x, and a box that adds a tag (Enter, or a choice of the names the library has). One control for
/// every place tags are edited.
/// </summary>
public sealed class TagEditor : StackPanel
{
    private readonly WrapPanel _chips = new();
    private readonly AutoCompleteBox _input = new()
    {
        Watermark = "Tag hinzufügen …",
        MinWidth = 180,
        FilterMode = AutoCompleteFilterMode.ContainsOrdinal,
        MinimumPrefixLength = 0,
        IsTextCompletionEnabled = false,
    };

    private readonly List<string> _tags = [];

    public TagEditor()
    {
        Spacing = 6;
        AutomationProperties.SetName(_input, "Tag hinzufügen");
        _input.GotFocus += (_, _) => _input.ItemsSource = CatalogService.List(CatalogKind.Tag).Select(entry => entry.Name).Where(name => !_tags.Contains(name, StringComparer.CurrentCultureIgnoreCase)).ToList();
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AddTyped();
            }
        };
        _input.DropDownClosed += (_, _) =>
        {
            if (_input.SelectedItem is string chosen)
            {
                Add(chosen);
                _input.Text = "";
                _input.SelectedItem = null;
            }
        };
        Children.Add(_chips);
        Children.Add(_input);
    }

    public event EventHandler? Changed;

    public IReadOnlyList<string> Tags
    {
        get => _tags;
        set
        {
            _tags.Clear();
            _tags.AddRange(value);
            Build();
        }
    }

    public AutoCompleteBox Input => _input;

    public bool IsReadOnly
    {
        get => !_input.IsVisible;
        set
        {
            _input.IsVisible = !value;
            Build();
        }
    }

    public void Add(string tag)
    {
        tag = tag.Trim();
        if (tag.Length == 0 || _tags.Contains(tag, StringComparer.CurrentCultureIgnoreCase))
        {
            return;
        }

        _tags.Add(tag);
        Build();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void AddTyped()
    {
        Add(_input.Text ?? "");
        _input.Text = "";
    }

    private void Build()
    {
        _chips.Children.Clear();
        var colours = CatalogService.List(CatalogKind.Tag).ToDictionary(entry => entry.Name, entry => entry.Color, StringComparer.CurrentCultureIgnoreCase);
        foreach (var tag in _tags)
        {
            var captured = tag;
            var chip = Chip(tag, colours.GetValueOrDefault(tag, ""), IsReadOnly ? null : () =>
            {
                _tags.Remove(captured);
                Build();
                Changed?.Invoke(this, EventArgs.Empty);
            });
            chip.Margin = new Thickness(0, 0, 6, 6);
            _chips.Children.Add(chip);
        }

        _chips.IsVisible = _tags.Count > 0;
    }

    /// <summary>A tag as a chip: its colour as a dot, its name, an x to remove it (when <paramref name="remove"/> is given).</summary>
    public static Border Chip(string name, string colour, Action? remove = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        if (colour.Length > 0 && Color.TryParse(colour, out var parsed))
        {
            dot.Fill = new SolidColorBrush(parsed);
        }
        else
        {
            dot.Use(Shape.FillProperty, "Mat.Accent");
        }

        row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = name, FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center });
        if (remove is not null)
        {
            var x = new Button { Content = new MatIcon { Icon = "x", Size = 12 }, Padding = new Thickness(2), MinHeight = 0, MinWidth = 0 }.Themed("MatButton.Icon");
            AutomationProperties.SetName(x, $"Tag {name} entfernen");
            x.Click += (_, _) => remove();
            row.Children.Add(x);
        }

        var chip = new Border { Child = row, CornerRadius = new CornerRadius(999), Padding = new Thickness(9, 3, remove is null ? 9 : 4, 3) };
        chip.Use(Border.BackgroundProperty, "Mat.Surface2");
        chip.Use(Border.BorderBrushProperty, "Mat.Border");
        chip.BorderThickness = new Thickness(1);
        return chip;
    }
}
