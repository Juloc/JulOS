using System.Text;
using System.Text.RegularExpressions;

namespace JulOS.Integrations.Ssh;

/// <summary>Was ein Agent vom Bildschirm sieht: Zeilen ohne Farben und Steuerzeichen (Ende ohne Leerzeichen), die Schreibmarke (Zeile und Spalte ab 1 wie im Terminal selbst).</summary>
public sealed record ScreenSnapshot(int Cols, int Rows, int CursorRow, int CursorCol, bool Alternate, string[] Lines, bool PasswordPrompt);

/// <summary>Zeilen aus dem Verlauf: ab der Nummer <c>From</c>, <c>Next</c> ist die Nummer nach der letzten, <c>Skipped</c> sind Zeilen, die schon aus dem Ring gefallen waren. Current: die angefangene Zeile unter der Schreibmarke.</summary>
public sealed record ScreenLines(string[] Lines, long Next, long Skipped, string Current);

/// <summary>
/// Bildschirm eines geteilten Terminals im Server (docs/MCP-TERMINAL.md): ein kleiner VT-Parser (Schreibmarke, Loeschen, Rollbereich, zweiter Bildschirm, Zeichensatz fuer Rahmen),
/// genug fuer htop, less, vim und top, dazu ein Ring der fertigen Zeilen (hoechstens <see cref="MaxLog"/>). Farben, Titel und Antworten an das Programm gibt es hier nicht:
/// das Terminal im Browser zeichnet und antwortet selbst, dieser Bildschirm liest nur mit. Gefuettert wird er aus demselben Strom, den die Kachel bekommt, und nur, solange geteilt ist.
/// Eine Zeile ist "fertig", wenn auf dem normalen Bildschirm ein Zeilenvorschub sie verlaesst (umgebrochene Zeilen werden wieder zusammengesetzt); der zweite Bildschirm
/// (Vollbildprogramme) schreibt nichts in den Ring. Alle Methoden sind threadsicher (ein Lock): die Pumpe des Relays schreibt, die Werkzeuge lesen.
/// </summary>
public sealed partial class TerminalScreen
{
    public const int MaxLog = 2000;
    private const int MaxParams = 32;

    private readonly object _lock = new();
    private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();
    private readonly char[] _chars = new char[16 * 1024 + 4];

    private int _cols, _rows;
    private int[][] _main, _alt, _buf;              // je Zelle ein Codepunkt; 0 = leer, -1 = zweite Haelfte eines breiten Zeichens
    private bool _altActive;
    private int _x, _y;
    private bool _wrapPending;                      // am rechten Rand: der naechste Buchstabe bricht erst um (wie xterm)
    private int _top, _bottom;                      // Rollbereich, beide Zeilen eingeschlossen
    private bool _appCursor, _autoWrap = true, _originMode, _insert, _g0Lines, _g1Lines, _shiftOut;
    private (int X, int Y, bool Origin, bool G0, bool G1) _saved, _savedMain;
    private bool[] _tabs;
    private int _lastPrinted = ' ';
    private char _highSurrogate;

    private enum St { Ground, Esc, EscSkip, Charset, Csi, Str, StrEsc }
    private St _st;
    private char _charsetFor;
    private readonly List<int> _params = [];
    private int _param = -1;
    private char _priv;
    private bool _csiIntermediate;

    private readonly string[] _log = new string[MaxLog];
    private long _logged;
    private readonly StringBuilder _wrapped = new();      // Teile einer langen Zeile, die schon umgebrochen sind

    private long _version;
    private long _changedAt = Environment.TickCount64;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TerminalScreen(int cols, int rows)
    {
        _cols = Math.Clamp(cols, SshProtocol.MinCols, SshProtocol.MaxCols);
        _rows = Math.Clamp(rows, SshProtocol.MinRows, SshProtocol.MaxRows);
        _main = Blank(_cols, _rows); _alt = Blank(_cols, _rows); _buf = _main;
        _bottom = _rows - 1;
        _tabs = Tabs(_cols);
    }

    private static int[][] Blank(int cols, int rows) => [.. Enumerable.Range(0, rows).Select(_ => new int[cols])];
    private static bool[] Tabs(int cols) => [.. Enumerable.Range(0, cols).Select(i => i > 0 && i % 8 == 0)];

    // ---------------------------------------------------------------- Lesen

    /// <summary>Wird nach jeder Ausgabe groesser; mit <see cref="WaitForChangeAsync"/> wartet ein Werkzeug auf die naechste.</summary>
    public long Version { get { lock (_lock) return _version; } }

    /// <summary>Wann zuletzt etwas kam (Environment.TickCount64).</summary>
    public long ChangedAt { get { lock (_lock) return _changedAt; } }

    /// <summary>Die Nummer der naechsten fertigen Zeile (so viele Zeilen sind seit dem Start fertig geworden).</summary>
    public long LogEnd { get { lock (_lock) return _logged; } }

    /// <summary>Anwendungsmodus der Pfeiltasten (vim, less): dann senden die Tasten ESC O statt ESC [.</summary>
    public bool AppCursor { get { lock (_lock) return _appCursor; } }

    public Task WaitForChangeAsync(long seen, CancellationToken ct)
    {
        lock (_lock) return _version != seen ? Task.CompletedTask : _changed.Task.WaitAsync(ct);
    }

    public ScreenSnapshot Snapshot()
    {
        lock (_lock)
        {
            var lines = new string[_rows];
            for (var r = 0; r < _rows; r++) lines[r] = RowText(r);
            return new ScreenSnapshot(_cols, _rows, _y + 1, _x + 1, _altActive, lines, PromptLocked());
        }
    }

    /// <summary>Fertige Zeilen ab <paramref name="from"/>, hoechstens die letzten <paramref name="max"/> davon.</summary>
    public ScreenLines ReadLog(long from, int max)
    {
        lock (_lock)
        {
            var oldest = Math.Max(0, _logged - MaxLog);
            var start = Math.Max(Math.Max(from, oldest), _logged - Math.Max(0, max));
            var skipped = Math.Max(0, start - Math.Max(from, 0));
            var lines = new string[_logged - start];
            for (var i = 0L; i < lines.Length; i++) lines[i] = _log[(start + i) % MaxLog];
            return new ScreenLines(lines, _logged, skipped, _altActive ? "" : CurrentLocked());
        }
    }

    /// <summary>Steht gerade eine Passwortabfrage auf dem Bildschirm (in der Zeile der Schreibmarke, oder ist sie leer, in der letzten beschriebenen darueber)?</summary>
    public bool PasswordPrompt { get { lock (_lock) return PromptLocked(); } }

    private bool PromptLocked()
    {
        for (var r = _y; r >= Math.Max(0, _y - 2); r--)
        {
            var text = r == _y && !_altActive ? CurrentLocked() : RowText(r);
            if (text.Length == 0) continue;
            return LooksLikePasswordPrompt(text);
        }
        return false;
    }

    // Abfragen von sudo, su, ssh, passwd, gpg, mysql ...: das Wort und am Ende ein Doppelpunkt (die Schreibmarke steht dahinter). Lieber einmal zu oft: dann tippt der Besitzer.
    [GeneratedRegex(@"(pass(word|wort|wd|phrase|code)|kennwort|\bpin\b|verification code|one-time|\botp\b|token code)[^\n]{0,120}[:：]\s*$", RegexOptions.IgnoreCase, 100)]
    private static partial Regex PromptPattern();

    public static bool LooksLikePasswordPrompt(string line)
    {
        try { return PromptPattern().IsMatch(line.Length > 300 ? line[^300..] : line); }
        catch (RegexMatchTimeoutException) { return true; }
    }

    private string RowText(int r)
    {
        var row = _buf[r];
        var sb = new StringBuilder(row.Length);
        foreach (var cp in row)
        {
            if (cp == -1) continue;
            if (cp == 0) sb.Append(' ');
            else sb.Append(char.ConvertFromUtf32(cp));
        }
        return sb.ToString().TrimEnd();
    }

    private string CurrentLocked() => _wrapped.Length == 0 ? RowText(_y) : (_wrapped + RowText(_y)).TrimEnd();

    // ---------------------------------------------------------------- Schreiben

    public void Resize(int cols, int rows)
    {
        lock (_lock)
        {
            cols = Math.Clamp(cols, SshProtocol.MinCols, SshProtocol.MaxCols);
            rows = Math.Clamp(rows, SshProtocol.MinRows, SshProtocol.MaxRows);
            if (cols == _cols && rows == _rows) return;
            _main = Copy(_main, cols, rows); _alt = Copy(_alt, cols, rows);
            _buf = _altActive ? _alt : _main;
            _cols = cols; _rows = rows;
            _top = 0; _bottom = rows - 1;
            _tabs = Tabs(cols);
            _x = Math.Min(_x, cols - 1); _y = Math.Min(_y, rows - 1); _wrapPending = false;
            Changed();
        }
    }

    // Kein Umbruch wie in xterm: oben links bleibt stehen, das Programm zeichnet nach einer Groessenaenderung ohnehin neu
    private static int[][] Copy(int[][] old, int cols, int rows)
    {
        var n = Blank(cols, rows);
        for (var r = 0; r < Math.Min(rows, old.Length); r++) Array.Copy(old[r], n[r], Math.Min(cols, old[r].Length));
        return n;
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            while (data.Length > 0)
            {
                var take = Math.Min(data.Length, 16 * 1024);
                var n = _utf8.GetChars(data[..take], _chars, flush: false);
                for (var i = 0; i < n; i++)
                {
                    var c = _chars[i];
                    if (char.IsHighSurrogate(c)) { _highSurrogate = c; continue; }
                    if (char.IsLowSurrogate(c)) { if (_highSurrogate != 0) Process(char.ConvertToUtf32(_highSurrogate, c)); _highSurrogate = '\0'; continue; }
                    _highSurrogate = '\0';
                    Process(c);
                }
                data = data[take..];
            }
            Changed();
        }
    }

    private void Changed()
    {
        _version++;
        _changedAt = Environment.TickCount64;
        var t = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.TrySetResult();
    }

    private void Process(int cp)
    {
        switch (_st)
        {
            case St.Ground:
                if (cp == 0x1b) _st = St.Esc;
                else if (cp < 0x20 || cp == 0x7f) Control(cp);
                else if (cp == 0x9b) StartCsi();
                else if (cp is 0x90 or 0x9d or 0x98 or 0x9e or 0x9f) _st = St.Str;
                else if (cp is >= 0x80 and < 0xa0) { /* uebrige C1-Zeichen: nichts */ }
                else Print(cp);
                break;
            case St.Esc: Escape(cp); break;
            case St.EscSkip:
                if (cp is >= 0x30 and <= 0x7e || cp == 0x1b) _st = cp == 0x1b ? St.Esc : St.Ground;
                break;
            case St.Charset:
                var lines = cp == '0';
                if (_charsetFor == '(') _g0Lines = lines; else if (_charsetFor == ')') _g1Lines = lines;
                _st = St.Ground;
                break;
            case St.Csi: Csi(cp); break;
            case St.Str:
                // OSC (Titel, Arbeitsverzeichnis), DCS und Co.: bis BEL oder ST, der Inhalt zaehlt hier nicht
                if (cp == 0x07 || cp == 0x9c) _st = St.Ground;
                else if (cp == 0x1b) _st = St.StrEsc;
                break;
            case St.StrEsc:
                _st = cp == '\\' ? St.Ground : cp == 0x1b ? St.StrEsc : St.Str;
                break;
        }
    }

    private void Escape(int cp)
    {
        _st = St.Ground;
        switch (cp)
        {
            case '[': StartCsi(); break;
            case ']' or 'P' or 'X' or '^' or '_': _st = St.Str; break;
            case '(' or ')' or '*' or '+': _charsetFor = (char)cp; _st = St.Charset; break;
            case '#' or ' ' or '%': _st = St.EscSkip; break;
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': Index(); break;
            case 'E': _x = 0; LineFeed(); break;
            case 'M': ReverseIndex(); break;
            case 'H': _tabs[_x] = true; break;
            case 'c': Reset(); break;
            case 0x1b: _st = St.Esc; break;
            default: break;                          // = > (Tastenblock) und alles andere: ohne Bedeutung fuer den Text
        }
    }

    private void StartCsi() { _st = St.Csi; _params.Clear(); _param = -1; _priv = '\0'; _csiIntermediate = false; }

    private void Csi(int cp)
    {
        if (cp is >= '0' and <= '9') { _param = Math.Min(9999, Math.Max(0, _param) * 10 + (cp - '0')); return; }
        if (cp is ';' or ':') { if (_params.Count < MaxParams) _params.Add(_param); _param = -1; return; }
        if (cp is '?' or '>' or '=' or '<') { if (_params.Count == 0 && _param < 0) _priv = (char)cp; return; }
        if (cp is >= 0x20 and <= 0x2f) { _csiIntermediate = true; return; }
        if (cp == 0x1b) { _st = St.Esc; return; }
        if (cp < 0x20) { Control(cp); return; }      // Steuerzeichen mitten in einer Folge wirken (wie in einem echten Terminal)
        if (cp is >= 0x40 and <= 0x7e)
        {
            if (_params.Count < MaxParams) _params.Add(_param);
            _st = St.Ground;
            if (!_csiIntermediate) Dispatch((char)cp);
            return;
        }
        _st = St.Ground;
    }

    private int P(int i, int fallback = 1) => i < _params.Count && _params[i] > 0 ? _params[i] : fallback;
    private int P0(int i) => i < _params.Count && _params[i] >= 0 ? _params[i] : 0;

    private void Dispatch(char f)
    {
        if (_priv == '?') { PrivateMode(f); return; }
        if (_priv != '\0') return;                    // > = <: Abfragen und Einstellungen, die den Text nicht aendern
        _wrapPending = f is 'm' && _wrapPending;      // nur Farben lassen einen anstehenden Umbruch stehen
        switch (f)
        {
            case '@': InsertChars(P(0)); break;
            case 'A': _y = Math.Max(_y >= _top ? _top : 0, _y - P(0)); break;
            case 'B': _y = Math.Min(_y <= _bottom ? _bottom : _rows - 1, _y + P(0)); break;
            case 'C' or 'a': _x = Math.Min(_cols - 1, _x + P(0)); break;
            case 'D': _x = Math.Max(0, _x - P(0)); break;
            case 'E': _y = Math.Min(_y <= _bottom ? _bottom : _rows - 1, _y + P(0)); _x = 0; break;
            case 'F': _y = Math.Max(_y >= _top ? _top : 0, _y - P(0)); _x = 0; break;
            case 'G' or '`': _x = Math.Clamp(P(0) - 1, 0, _cols - 1); break;
            case 'H' or 'f': MoveTo(P(0) - 1, P(1) - 1); break;
            case 'd': MoveTo(P(0) - 1, _x); break;
            case 'e': _y = Math.Min(_rows - 1, _y + P(0)); break;
            case 'I': for (var i = 0; i < P(0); i++) NextTab(); break;
            case 'Z': for (var i = 0; i < P(0); i++) { do _x = Math.Max(0, _x - 1); while (_x > 0 && !_tabs[_x]); } break;
            case 'J': EraseDisplay(P0(0)); break;
            case 'K': EraseLine(P0(0)); break;
            case 'L': if (_y >= _top && _y <= _bottom) { ScrollDown(_y, _bottom, P(0)); _x = 0; } break;
            case 'M': if (_y >= _top && _y <= _bottom) { ScrollUp(_y, _bottom, P(0)); _x = 0; } break;
            case 'P': DeleteChars(P(0)); break;
            case 'X': for (int i = 0, n = P(0); i < n && _x + i < _cols; i++) _buf[_y][_x + i] = 0; break;
            case 'S': ScrollUp(_top, _bottom, P(0)); break;
            case 'T': if (_params.Count <= 1) ScrollDown(_top, _bottom, P(0)); break;      // mit mehr Werten ist es die Mausverfolgung
            case 'b': for (int i = 0, n = Math.Min(P(0), _cols * _rows); i < n; i++) Print(_lastPrinted); break;
            case 'g': if (P0(0) == 3) Array.Fill(_tabs, false); else if (P0(0) == 0) _tabs[_x] = false; break;
            case 'h' or 'l': if (_params.Contains(4)) _insert = f == 'h'; break;
            case 'r':
                var top = P(0) - 1; var bottom = P(1, _rows) - 1;
                if (top < bottom && bottom < _rows) { _top = top; _bottom = bottom; MoveTo(0, 0); }
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            default: break;                           // m (Farben), n (Abfrage: antwortet der Browser), t, q ...: nichts fuer den Text
        }
    }

    private void PrivateMode(char f)
    {
        var on = f == 'h';
        if (f is not ('h' or 'l')) return;
        foreach (var p in _params)
        {
            switch (p)
            {
                case 1: _appCursor = on; break;
                case 6: _originMode = on; MoveTo(0, 0); break;
                case 7: _autoWrap = on; break;
                case 47 or 1047: SwitchScreen(on, clear: p == 1047 && on); break;
                case 1048: if (on) SaveCursor(); else RestoreCursor(); break;
                case 1049:
                    if (on && !_altActive) { _savedMain = (_x, _y, _originMode, _g0Lines, _g1Lines); SwitchScreen(true, clear: true); }
                    else if (!on && _altActive) { SwitchScreen(false, clear: false); (_x, _y, _originMode, _g0Lines, _g1Lines) = _savedMain; }
                    break;
                default: break;
            }
        }
    }

    private void SwitchScreen(bool alt, bool clear)
    {
        if (alt == _altActive) return;
        _altActive = alt;
        _buf = alt ? _alt : _main;
        if (alt && clear) foreach (var row in _alt) Array.Clear(row);
        _wrapPending = false;
        _wrapped.Clear();
    }

    private void MoveTo(int row, int col)
    {
        if (_originMode) { row += _top; _y = Math.Clamp(row, _top, _bottom); }
        else _y = Math.Clamp(row, 0, _rows - 1);
        _x = Math.Clamp(col, 0, _cols - 1);
        _wrapPending = false;
        _wrapped.Clear();                            // die Schreibmarke springt: eine angefangene lange Zeile gilt nicht mehr
    }

    private void Control(int cp)
    {
        switch (cp)
        {
            case 0x08: if (_x > 0) _x--; _wrapPending = false; break;
            case 0x09: NextTab(); break;
            case 0x0a or 0x0b or 0x0c: LineFeed(); break;
            case 0x0d: _x = 0; _wrapPending = false; break;
            case 0x0e: _shiftOut = true; break;
            case 0x0f: _shiftOut = false; break;
            default: break;                           // BEL und der Rest
        }
    }

    private void NextTab()
    {
        do _x++; while (_x < _cols - 1 && !_tabs[_x]);
        _x = Math.Min(_x, _cols - 1);
        _wrapPending = false;
    }

    private void Print(int cp)
    {
        var width = Width(cp);
        if (width == 0) return;                       // kombinierende Zeichen und Variantenwaehler: gehoeren zum vorigen, fuer den Text ohne Bedeutung
        if ((_shiftOut ? _g1Lines : _g0Lines) && cp is >= 0x5f and <= 0x7e) cp = LineChars[cp - 0x5f];
        if (_wrapPending && _autoWrap) Wrap();
        if (width == 2 && _x == _cols - 1) { if (_autoWrap) Wrap(); else return; }
        var row = _buf[_y];
        if (_insert) { Array.Copy(row, _x, row, Math.Min(_cols - 1, _x + width), Math.Max(0, _cols - _x - width)); }
        if (row[_x] == -1 && _x > 0) row[_x - 1] = 0;                                       // eine halbe Breite ueberschrieben: die andere Haelfte verschwindet mit
        row[_x] = cp;
        if (width == 2) row[_x + 1] = -1;
        else if (_x + 1 < _cols && row[_x + 1] == -1) row[_x + 1] = 0;
        _lastPrinted = cp;
        if (_x + width >= _cols) { _x = _cols - 1; _wrapPending = _autoWrap; }
        else _x += width;
    }

    private void Wrap()
    {
        if (!_altActive) _wrapped.Append(RowTextRaw(_y));
        _x = 0;
        Index();
    }

    private string RowTextRaw(int r)
    {
        var sb = new StringBuilder(_cols);
        foreach (var cp in _buf[r]) { if (cp == -1) continue; sb.Append(cp == 0 ? " " : char.ConvertFromUtf32(cp)); }
        return sb.ToString();
    }

    /// <summary>Zeilenvorschub: auf dem normalen Bildschirm wird die Zeile (mit ihren umgebrochenen Teilen) fertig und kommt in den Ring.</summary>
    private void LineFeed()
    {
        if (!_altActive)
        {
            _log[_logged % MaxLog] = CurrentLocked();
            _logged++;
            _wrapped.Clear();
        }
        Index();
    }

    private void Index()
    {
        _wrapPending = false;
        if (_y == _bottom) ScrollUp(_top, _bottom, 1);
        else if (_y < _rows - 1) _y++;
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (_y == _top) ScrollDown(_top, _bottom, 1);
        else if (_y > 0) _y--;
    }

    private void ScrollUp(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        for (var i = 0; i < n; i++)
        {
            var first = _buf[top];
            for (var r = top; r < bottom; r++) _buf[r] = _buf[r + 1];
            Array.Clear(first);
            _buf[bottom] = first;
        }
    }

    private void ScrollDown(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        for (var i = 0; i < n; i++)
        {
            var last = _buf[bottom];
            for (var r = bottom; r > top; r--) _buf[r] = _buf[r - 1];
            Array.Clear(last);
            _buf[top] = last;
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                Array.Clear(_buf[_y], _x, _cols - _x);
                for (var r = _y + 1; r < _rows; r++) Array.Clear(_buf[r]);
                break;
            case 1:
                for (var r = 0; r < _y; r++) Array.Clear(_buf[r]);
                Array.Clear(_buf[_y], 0, Math.Min(_cols, _x + 1));
                break;
            default:
                foreach (var row in _buf) Array.Clear(row);
                _wrapped.Clear();
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var row = _buf[_y];
        if (mode == 0) Array.Clear(row, _x, _cols - _x);
        else if (mode == 1) Array.Clear(row, 0, Math.Min(_cols, _x + 1));
        else Array.Clear(row);
    }

    private void InsertChars(int n)
    {
        var row = _buf[_y];
        n = Math.Min(n, _cols - _x);
        Array.Copy(row, _x, row, _x + n, _cols - _x - n);
        Array.Clear(row, _x, n);
    }

    private void DeleteChars(int n)
    {
        var row = _buf[_y];
        n = Math.Min(n, _cols - _x);
        Array.Copy(row, _x + n, row, _x, _cols - _x - n);
        Array.Clear(row, _cols - n, n);
    }

    private void SaveCursor() => _saved = (_x, _y, _originMode, _g0Lines, _g1Lines);

    private void RestoreCursor()
    {
        (_x, _y, _originMode, _g0Lines, _g1Lines) = _saved;
        _x = Math.Min(_x, _cols - 1); _y = Math.Min(_y, _rows - 1);
        _wrapPending = false;
    }

    private void Reset()
    {
        _main = Blank(_cols, _rows); _alt = Blank(_cols, _rows); _buf = _main; _altActive = false;
        _x = _y = 0; _top = 0; _bottom = _rows - 1; _wrapPending = false;
        _appCursor = _originMode = _insert = _g0Lines = _g1Lines = _shiftOut = false; _autoWrap = true;
        _saved = _savedMain = default; _tabs = Tabs(_cols); _wrapped.Clear();
    }

    // DEC-Zeichensatz fuer Rahmen (ESC ( 0), Zeichen 0x5f bis 0x7e: htop, mc und dialog zeichnen ihre Linien damit
    private static readonly int[] LineChars = [.. " ◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·".Select(c => (int)c)];

    /// <summary>Breite eines Zeichens in Zellen: 0 (kombinierend), 1 oder 2 (ostasiatisch breit, Emoji). Grob wie wcwidth, genug, damit die Spalten stimmen.</summary>
    internal static int Width(int cp) => cp switch
    {
        < 0x300 => 1,
        <= 0x36f => 0,
        >= 0x1ab0 and <= 0x1aff or >= 0x1dc0 and <= 0x1dff or >= 0x20d0 and <= 0x20ff or >= 0xfe20 and <= 0xfe2f or >= 0x200b and <= 0x200f or >= 0xfe00 and <= 0xfe0f => 0,
        >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0x303e or >= 0x3041 and <= 0xa4cf or >= 0xac00 and <= 0xd7a3 or >= 0xf900 and <= 0xfaff or >= 0xfe30 and <= 0xfe4f
            or >= 0xff00 and <= 0xff60 or >= 0xffe0 and <= 0xffe6 or >= 0x1f300 and <= 0x1f64f or >= 0x1f900 and <= 0x1f9ff or >= 0x20000 and <= 0x3fffd => 2,
        _ => 1,
    };
}
