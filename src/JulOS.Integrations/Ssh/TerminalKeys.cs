namespace JulOS.Integrations.Ssh;

/// <summary>
/// Benannte Tasten fuer <c>terminal_send</c> (docs/MCP-TERMINAL.md) als die Bytes, die xterm im Browser fuer dieselbe Taste schickt: Enter, Tab, Esc, Strg+Buchstabe, Pfeile
/// (im Anwendungsmodus von vim und less mit ESC O), Bild auf/ab, Pos1/Ende, Ruecktaste, Entf, F1 bis F12, Alt+Zeichen. Gross- und Kleinschreibung zaehlen nicht, "Ctrl-C" geht wie "Ctrl+C".
/// </summary>
public static class TerminalKeys
{
    private static readonly Dictionary<string, string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = "\r", ["return"] = "\r", ["tab"] = "\t", ["shift+tab"] = "\x1b[Z", ["esc"] = "\x1b", ["escape"] = "\x1b",
        ["backspace"] = "\x7f", ["delete"] = "\x1b[3~", ["del"] = "\x1b[3~", ["insert"] = "\x1b[2~", ["space"] = " ",
        ["pageup"] = "\x1b[5~", ["pgup"] = "\x1b[5~", ["pagedown"] = "\x1b[6~", ["pgdn"] = "\x1b[6~",
        ["f1"] = "\x1bOP", ["f2"] = "\x1bOQ", ["f3"] = "\x1bOR", ["f4"] = "\x1bOS", ["f5"] = "\x1b[15~", ["f6"] = "\x1b[17~", ["f7"] = "\x1b[18~", ["f8"] = "\x1b[19~",
        ["f9"] = "\x1b[20~", ["f10"] = "\x1b[21~", ["f11"] = "\x1b[23~", ["f12"] = "\x1b[24~",
    };

    // Tasten, die im Anwendungsmodus (DECCKM) ESC O statt ESC [ senden
    private static readonly Dictionary<string, char> Cursor = new(StringComparer.OrdinalIgnoreCase)
    {
        ["up"] = 'A', ["arrowup"] = 'A', ["down"] = 'B', ["arrowdown"] = 'B', ["right"] = 'C', ["arrowright"] = 'C', ["left"] = 'D', ["arrowleft"] = 'D', ["home"] = 'H', ["end"] = 'F',
    };

    /// <summary>Die Bytes (als Text) einer Taste oder null, wenn es den Namen nicht gibt.</summary>
    public static string? Bytes(string? name, bool appCursor = false)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 20) return null;
        var n = name.Trim().Replace(" ", "").Replace('-', '+');
        if (n == "+") return null;
        if (Fixed.TryGetValue(n, out var s)) return s;
        if (Cursor.TryGetValue(n, out var c)) return (appCursor ? "\x1bO" : "\x1b[") + c;
        var plus = n.IndexOf('+');
        if (plus <= 0 || plus == n.Length - 1) return null;
        var mod = n[..plus].ToLowerInvariant();
        var rest = n[(plus + 1)..];
        if (mod is "alt" or "meta") return rest.Length == 1 && rest[0] >= 0x20 && rest[0] != 0x7f ? "\x1b" + rest : Bytes(rest, appCursor) is { } inner ? "\x1b" + inner : null;
        if (mod is not ("ctrl" or "control" or "strg")) return null;
        if (rest.Equals("space", StringComparison.OrdinalIgnoreCase)) return "\0";
        if (rest.Length != 1) return null;
        var ch = char.ToLowerInvariant(rest[0]);
        return ch switch
        {
            >= 'a' and <= 'z' => ((char)(ch - 'a' + 1)).ToString(),
            '@' or '2' => "\0",
            '[' or '3' => "\x1b",
            '\\' or '4' => "\x1c",
            ']' or '5' => "\x1d",
            '^' or '6' => "\x1e",
            '_' or '7' => "\x1f",
            '?' or '8' => "\x7f",
            _ => null,
        };
    }
}
