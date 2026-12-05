using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;

namespace ThixPaper.Controls;

/// <summary>
/// A date typed as <c>TT.MM.JJJJ</c> (also <c>14.3.26</c>, <c>2026-03-14</c>); empty is no date. One control for every date of a form, so they all read and look
/// the same in MatDesktop's text field.
/// </summary>
public sealed class DateBox : TextBox
{
    private static readonly string[] Formats = ["d.M.yyyy", "dd.MM.yyyy", "d.M.yy", "yyyy-MM-dd"];

    public DateBox(string automationName)
    {
        Watermark = "TT.MM.JJJJ";
        MaxLength = 10;
        AutomationProperties.SetName(this, automationName);
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <summary>The date shown (null: none, or one that cannot be read – see <see cref="TryValue"/>).</summary>
    public DateOnly? Value
    {
        get => TryValue(out var value) ? value : null;
        set => Text = value?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>The date typed; false when something is typed that is no date.</summary>
    public bool TryValue(out DateOnly? value)
    {
        value = null;
        var text = (Text ?? "").Trim();
        if (text.Length == 0)
        {
            return true;
        }

        if (DateOnly.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            value = date;
            return true;
        }

        return false;
    }
}
