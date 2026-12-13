using System.Globalization;
using System.Text;

namespace JulOS.Tools;

/// <summary>
/// What a text of the AI app looks like on the sheet of an approval (docs/TOOL-STATEMENTS.md, "Nothing the person approves is hidden without a mark"): zero-width and bidi marks are removed (a value cannot read in another order than it is sent),
/// runs of white space collapse (padding cannot push the real payload out of view), and a long text is cut with a visible mark and the sheet offers the whole cleaned text. Pure: only the TEXT SHOWN changes; the fingerprint the buttons echo is made of the
/// real bytes, so what is allowed is exactly what was sent.
/// </summary>
public static class SheetText
{
    /// <summary>How much of the values, the preview and a line (title, reason, name) the sheet shows before it cuts.</summary>
    public const int ValueLimit = 600, PreviewLimit = 300, LineLimit = 200;

    /// <summary>The text without format characters (zero-width, bidi, soft hyphen, tags), control characters and the fillers that look like space; a run of white space is one space, or one line break when it holds one; no white space at either end.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        var gap = false;
        var line = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0) continue;                    // letters that draw nothing
            if (Rune.IsWhiteSpace(rune))
            {
                gap = true;
                line |= rune.Value is '\n' or '\r' or 0x85 or 0x2028 or 0x2029;
                continue;
            }
            if (category is UnicodeCategory.Format or UnicodeCategory.Control) continue;
            if (gap && sb.Length > 0) sb.Append(line ? '\n' : ' ');
            gap = false;
            line = false;
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    /// <summary>The first <paramref name="limit"/> characters of an already cleaned text (never half of a surrogate pair), and how many characters are left out.</summary>
    public static (string Shown, int Hidden) Cut(string cleaned, int limit)
    {
        if (cleaned.Length <= limit) return (cleaned, 0);
        var end = limit;
        if (char.IsHighSurrogate(cleaned[end - 1])) end--;
        return (cleaned[..end], cleaned.Length - end);
    }

    /// <summary>The visible mark of a cut: the same in every language.</summary>
    public static string Mark(int hidden) => "… +" + hidden.ToString(CultureInfo.InvariantCulture);

    /// <summary>The text as it is shown: cleaned, and cut with the mark when it is longer than <paramref name="limit"/>.</summary>
    public static string Show(string? text, int limit = LineLimit)
    {
        var (shown, hidden) = Cut(Clean(text), limit);
        return hidden == 0 ? shown : shown + Mark(hidden);
    }
}
