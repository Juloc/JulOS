using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Integrations.Ssh;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Die vier Werkzeuge des geteilten Terminals (docs/MCP-TERMINAL.md): auflisten, lesen, tippen, warten. Sie sehen nur Terminals, die der Besitzer mit genau diesem Zugang teilt;
/// jedes andere ist "nicht gefunden", ob es das gibt oder nicht. Bei jedem Aufruf gilt noch einmal: der Zugang darf den Host lesen, und die Sitzung des Besitzers lebt; sonst endet
/// das Teilen. Es gibt kein Werkzeug, das ein Terminal oeffnet, mit einem anderen Host verbindet, eine Einstellung aendert oder die Zeit verlaengert (der Test sucht danach).
/// Was zurueckgeht, ist Text ohne Steuerzeichen, gereinigt (<see cref="McpRedact"/>) und begrenzt; nie geht ein Inhalt in den Verlauf.
/// </summary>
internal sealed class McpTerminalTools(TerminalShares shares, AuthService auth)
{
    private const string TerminalArg = "\"terminal\":{\"type\":\"string\",\"description\":\"Id from terminals_list\"}";

    public static readonly McpToolDef[] Defs =
    [
        new("terminals_list", "List shared terminals", "The terminals the owner has shared with this access right now: id, connection, host, size, since and until when. Empty unless the owner shared a terminal tile.",
            """{"type":"object","properties":{},"additionalProperties":false}"""),
        new("terminal_read", "Read a shared terminal", "Plain text of a shared terminal (no colours or escape codes) and the cursor (row and col from 1). mode screen: the visible screen (for htop, vim, less, top). " +
            "mode new: lines finished since your last read of new or wait, plus the current line (for shells and logs). mode scrollback: the last lines (up to 2000).",
            "{\"type\":\"object\",\"properties\":{" + TerminalArg + ",\"mode\":{\"type\":\"string\",\"enum\":[\"screen\",\"new\",\"scrollback\"],\"description\":\"Default screen\"},\"lines\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":2000,\"description\":\"For new and scrollback: at most this many lines (default 200)\"}},\"required\":[\"terminal\"],\"additionalProperties\":false}"),
        new("terminal_send", "Type into a shared terminal", "Types text and then named keys into a shared terminal, as the owner would. Keys: Enter, Tab, Shift+Tab, Esc, Backspace, Delete, Up, Down, Left, Right, Home, End, PageUp, PageDown, " +
            "F1 to F12, Space, Ctrl+<letter> (Ctrl+C, Ctrl+D ...), Alt+<char>. Refused with password_prompt while the screen asks for a password: then ask the owner to type it in the tile.",
            "{\"type\":\"object\",\"properties\":{" + TerminalArg + ",\"text\":{\"type\":\"string\",\"maxLength\":" + McpRules.MaxTerminalText + ",\"description\":\"Text to type (a newline types Enter)\"},\"keys\":{\"type\":\"array\",\"maxItems\":" + McpRules.MaxTerminalKeys + ",\"items\":{\"type\":\"string\"},\"description\":\"Named keys, typed after the text\"}},\"required\":[\"terminal\"],\"additionalProperties\":false}",
            ReadOnly: false),
        new("terminal_wait", "Wait for a shared terminal", "Waits until the output contains the text until (plain text, not a pattern), or the terminal has been quiet for quiet_ms, at most timeout_ms (up to 60000). Answers like terminal_read mode new, with the reason. " +
            "until is searched in the lines finished since your last read and, once new output came, in the current line. The echo of what you typed counts as output too: let the command print a marker (for example echo done-$? and until done-0) or use quiet_ms.",
            "{\"type\":\"object\",\"properties\":{" + TerminalArg + ",\"until\":{\"type\":\"string\",\"maxLength\":200},\"quiet_ms\":{\"type\":\"integer\",\"minimum\":100,\"maximum\":60000},\"timeout_ms\":{\"type\":\"integer\",\"minimum\":100,\"maximum\":" + McpRules.MaxWaitMs + ",\"description\":\"Default 30000\"}},\"required\":[\"terminal\"],\"additionalProperties\":false}"),
    ];

    public static bool Is(string? name) => Defs.Any(d => d.Name == name);

    private static McpOutcome Fail(string code, string? message = null, string? host = null) =>
        new(code, host, JsonSerializer.Serialize(new McpToolError(code, message), McpJson.Default.McpToolError), true);

    private static McpOutcome Ok(string code, string? host, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var clean = McpRedact.Json(doc.RootElement);
        return clean.Length > McpRules.MaxAnswerChars ? Fail("too_large", "The answer is longer than allowed.", host) : new McpOutcome(code, host, clean, false);
    }

    private static string? Str(JsonElement args, string name, out bool wrong)
    {
        wrong = false;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String) { wrong = true; return null; }
        return v.GetString();
    }

    private static int? Int(JsonElement args, string name, int min, int max, out bool wrong)
    {
        wrong = false;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var n)) { wrong = true; return null; }
        return Math.Clamp(n, min, max);
    }

    /// <param name="audit">schreibt den Eintrag im Verlauf (Code, Host); terminal_send ruft es vor dem Tippen, und ohne Eintrag wird nicht getippt</param>
    public async Task<McpOutcome> CallAsync(McpClient client, string tool, JsonElement args, Func<string, string?, Task<bool>> audit, CancellationToken ct)
    {
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) return Fail("bad_args", "arguments must be an object.");
        if (tool == "terminals_list")
        {
            var list = new List<McpTerminalEntry>();
            foreach (var s in await shares.ForClientAsync(client.Id))
                if (await AllowedAsync(client, s, ct)) list.Add(new McpTerminalEntry(s.Id, s.Terminal.ConnectionName, s.HostName, s.Terminal.Cols, s.Terminal.Rows, s.Since, s.Until));
            return Ok("ok", null, JsonSerializer.Serialize(new McpTerminalsAnswer([.. list]), McpJson.Default.McpTerminalsAnswer));
        }

        var id = Str(args, "terminal", out var bad);
        if (bad || id is null) return Fail("bad_args", "terminal is required (id from terminals_list).");
        var share = await shares.FindAsync(client.Id, id);
        // ein Terminal eines anderen Zugangs, ein beendetes und eines, das es nie gab: dieselbe Antwort
        if (share is null || !await AllowedAsync(client, share, ct)) return Fail("terminal_not_found", "No such shared terminal.");

        return tool switch
        {
            "terminal_read" => Read(share, args),
            "terminal_send" => await SendAsync(share, args, audit, ct),
            "terminal_wait" => await WaitAsync(share, args, ct),
            _ => Fail("unknown_tool"),
        };
    }

    /// <summary>Was beim Teilen galt, muss noch gelten: der Zugang liest den Host, und die Sitzung des Besitzers lebt (sonst hat er sich abgemeldet). Sonst endet das Teilen hier.</summary>
    private async Task<bool> AllowedAsync(McpClient client, TerminalShare s, CancellationToken ct)
    {
        if (s.UserId != client.UserId || !client.CanRead(s.HostId)) { await shares.EndAsync(s, "no_access"); return false; }
        if (!await auth.IsSessionAliveAsync(s.AppSession, ct)) { await shares.EndAsync(s, "sign-out"); return false; }
        return true;
    }

    private static McpCursor CursorOf(ScreenSnapshot snap) => new(snap.CursorRow, snap.CursorCol);

    private McpOutcome Read(TerminalShare share, JsonElement args)
    {
        var mode = Str(args, "mode", out var bad) ?? "screen";
        var lines = Int(args, "lines", 1, TerminalScreen.MaxLog, out var badLines) ?? 200;
        if (bad || badLines || mode is not ("screen" or "new" or "scrollback")) return Fail("bad_args", "mode is screen, new or scrollback; lines is a number.", share.HostName);
        var snap = share.Screen.Snapshot();
        if (mode == "screen")
            return Ok("ok", share.HostName, JsonSerializer.Serialize(new McpScreenAnswer(share.Id, "screen", snap.Cols, snap.Rows, snap.Alternate, CursorOf(snap), McpRedact.Lines(snap.Lines), snap.PasswordPrompt), McpJson.Default.McpScreenAnswer));
        if (mode == "new") return LinesAnswer(share, "new", NewLines(share, lines), snap, null);
        return LinesAnswer(share, "scrollback", share.Screen.ReadLog(share.Screen.LogEnd - lines, lines), snap, null);
    }

    private static ScreenLines NewLines(TerminalShare share, int max)
    {
        var got = share.Screen.ReadLog(Interlocked.Read(ref share.Mark), max);
        Interlocked.Exchange(ref share.Mark, got.Next);
        return got;
    }

    /// <summary>Zeilen als Antwort; waere sie zu lang, fallen die aeltesten Zeilen weg (truncated), statt dass die Antwort fehlt.</summary>
    private static McpOutcome LinesAnswer(TerminalShare share, string mode, ScreenLines got, ScreenSnapshot snap, string? reason)
    {
        var lines = McpRedact.Lines(got.Lines);
        var hint = snap.Alternate && mode != "scrollback" ? "A full-screen program is running: read mode screen." : null;
        for (var dropped = 0; ; )
        {
            var answer = new McpLinesAnswer(share.Id, mode, lines, got.Current, got.Skipped + dropped, dropped > 0, snap.Alternate, CursorOf(snap), snap.PasswordPrompt, reason, hint);
            var outcome = Ok(reason is "timeout" ? "timeout" : "ok", share.HostName, JsonSerializer.Serialize(answer, McpJson.Default.McpLinesAnswer));
            if (outcome.Code != "too_large" || lines.Length == 0) return outcome;
            var keep = lines.Length / 2;
            dropped += lines.Length - keep;
            lines = lines[^keep..];
        }
    }

    private static async Task<McpOutcome> SendAsync(TerminalShare share, JsonElement args, Func<string, string?, Task<bool>> audit, CancellationToken ct)
    {
        var text = Str(args, "text", out var badText);
        if (badText || text is { Length: > McpRules.MaxTerminalText }) return Fail("bad_args", $"text is a string of at most {McpRules.MaxTerminalText} characters.", share.HostName);
        var keys = new List<string>();
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("keys", out var k) && k.ValueKind != JsonValueKind.Null)
        {
            if (k.ValueKind != JsonValueKind.Array || k.GetArrayLength() > McpRules.MaxTerminalKeys || k.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                return Fail("bad_args", $"keys is a list of at most {McpRules.MaxTerminalKeys} key names.", share.HostName);
            keys.AddRange(k.EnumerateArray().Select(x => x.GetString()!));
        }
        if (string.IsNullOrEmpty(text) && keys.Count == 0) return Fail("bad_args", "Give text, keys or both.", share.HostName);

        // Passwoerter tippt der Besitzer: steht eine Abfrage auf dem Bildschirm, geht nichts hinein (auch kein Enter, das ein leeres Passwort schicken wuerde)
        if (share.Screen.PasswordPrompt)
            return Fail("password_prompt", "The terminal asks for a password. Passwords are typed by the owner in the tile, never by an agent: ask the owner to type it, then wait.", share.HostName);

        var appCursor = share.Screen.AppCursor;
        var sb = new StringBuilder(text?.Replace("\r\n", "\r").Replace('\n', '\r') ?? "");     // ein Zeilenumbruch im Text ist ein Enter (das Terminal sendet CR)
        foreach (var name in keys)
        {
            if (TerminalKeys.Bytes(name, appCursor) is not { } bytes) return Fail("bad_args", "Unknown key name (see the tool description).", share.HostName);
            sb.Append(bytes);
        }
        var data = Encoding.UTF8.GetBytes(sb.ToString());
        // Wie bei den Aktionen auf Hosts: ohne Eintrag im Verlauf keine Eingabe
        if (!await audit("ok", share.HostName)) return Fail("internal_error", null, share.HostName) with { Audited = true };
        await share.Terminal.WriteAsync(data, ct);
        return Ok("ok", share.HostName, JsonSerializer.Serialize(new McpSentAnswer(share.Id, data.Length), McpJson.Default.McpSentAnswer)) with { Audited = true };
    }

    private static async Task<McpOutcome> WaitAsync(TerminalShare share, JsonElement args, CancellationToken ct)
    {
        var until = Str(args, "until", out var badUntil);
        var quiet = Int(args, "quiet_ms", 100, McpRules.MaxWaitMs, out var badQuiet);
        var timeout = Int(args, "timeout_ms", 100, McpRules.MaxWaitMs, out var badTimeout) ?? 30_000;
        if (badUntil || badQuiet || badTimeout || until is { Length: > 200 }) return Fail("bad_args", "until is a short text, quiet_ms and timeout_ms are numbers (at most 60000).", share.HostName);
        if (string.IsNullOrEmpty(until) && quiet is null) quiet = 1000;
        if (Interlocked.Increment(ref share.Waits) > McpRules.MaxWaitsPerTerminal)
        {
            Interlocked.Decrement(ref share.Waits);
            return Fail("busy", "Too many waits on this terminal at once.", share.HostName);
        }
        try
        {
            var reason = await WaitForAsync(share, until, quiet, timeout, ct);
            return LinesAnswer(share, "new", NewLines(share, 200), share.Screen.Snapshot(), reason);
        }
        finally { Interlocked.Decrement(ref share.Waits); }
    }

    /// <summary>Wartet auf den Text in neuer Ausgabe (fertige Zeilen seit dem letzten Lesen, die angefangene Zeile, im Vollbild der Bildschirm nach einer Aenderung) oder auf Stille.</summary>
    private static async Task<string> WaitForAsync(TerminalShare share, string? until, int? quietMs, int timeoutMs, CancellationToken ct)
    {
        var screen = share.Screen;
        var start = Environment.TickCount64;
        var startVersion = screen.Version;
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(ct, share.Terminal.Gone);
        while (true)
        {
            var version = screen.Version;
            if (!string.IsNullOrEmpty(until) && Contains(share, until, version != startVersion)) return "until";
            var now = Environment.TickCount64;
            var quietFor = now - Math.Max(screen.ChangedAt, start);
            if (quietMs is { } q && quietFor >= q) return "quiet";
            var left = timeoutMs - (now - start);
            if (left <= 0) return "timeout";
            if (share.Terminal.IsGone) return "ended";
            var nap = quietMs is { } qq ? Math.Min(left, Math.Max(10, qq - quietFor)) : left;
            // je Runde ein eigenes Ende: die Aufgabe, die nicht gewonnen hat, wird gleich abgebrochen und haelt keinen Zeitgeber offen
            using (var round = CancellationTokenSource.CreateLinkedTokenSource(gone.Token))
            {
                try { await Task.WhenAny(screen.WaitForChangeAsync(version, round.Token), Task.Delay(TimeSpan.FromMilliseconds(nap), round.Token)); }
                catch (OperationCanceledException) { /* unten */ }
                await round.CancelAsync();
            }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            if (share.Terminal.IsGone) return "ended";
        }
    }

    private static bool Contains(TerminalShare share, string until, bool changed)
    {
        var got = share.Screen.ReadLog(Interlocked.Read(ref share.Mark), TerminalScreen.MaxLog);
        if (got.Lines.Any(l => l.Contains(until, StringComparison.Ordinal))) return true;
        // die angefangene Zeile und der Vollbildschirm zaehlen erst nach neuer Ausgabe: sonst passte "$ " sofort auf die Eingabezeile, in der gerade getippt wird
        if (!changed) return false;
        if (got.Current.Contains(until, StringComparison.Ordinal)) return true;
        var snap = share.Screen.Snapshot();
        return snap.Alternate && snap.Lines.Any(l => l.Contains(until, StringComparison.Ordinal));
    }
}
