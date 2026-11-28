using System.Text;
using JulOS.Integrations.Ssh;

namespace JulOS.Backend.Tests;

/// <summary>Der Bildschirm im Server fuer geteilte Terminals (docs/MCP-TERMINAL.md): reine Logik, ohne Netz. Geprueft wird, was htop, less, vim, top und eine Shell wirklich schicken.</summary>
public sealed class TerminalScreenTests
{
    private static TerminalScreen Screen(string text, int cols = 20, int rows = 5)
    {
        var s = new TerminalScreen(cols, rows);
        s.Feed(Encoding.UTF8.GetBytes(text));
        return s;
    }

    [Fact]
    public void Plain_lines_land_in_the_log_and_the_current_line_stays_open()
    {
        var s = Screen("hallo\r\nwelt\r\n$ ");
        var snap = s.Snapshot();
        Assert.Equal(["hallo", "welt", "$", "", ""], snap.Lines);
        Assert.Equal((3, 3), (snap.CursorRow, snap.CursorCol));
        var log = s.ReadLog(0, 100);
        Assert.Equal(["hallo", "welt"], log.Lines);
        Assert.Equal("$", log.Current);
        Assert.Equal(2, log.Next);
        Assert.Empty(s.ReadLog(log.Next, 100).Lines);               // "new" nach dem Lesen: nichts Neues
    }

    [Fact]
    public void Colours_titles_and_queries_are_dropped_and_utf8_split_across_reads_is_joined()
    {
        var s = new TerminalScreen(20, 3);
        s.Feed(Encoding.UTF8.GetBytes("\x1b]0;mein titel\x07\x1b[1;31mrot\x1b[0m \x1b[6n"));
        var bytes = Encoding.UTF8.GetBytes("grüß\r\n");
        s.Feed(bytes.AsSpan(0, 3)); s.Feed(bytes.AsSpan(3));         // "ü" ist zwischen zwei Lesungen geteilt
        Assert.Equal("rot grüß", s.ReadLog(0, 10).Lines[0]);
        Assert.DoesNotContain("titel", string.Join("\n", s.Snapshot().Lines));
    }

    [Fact]
    public void Cursor_moves_and_erases_like_a_vt100()
    {
        var s = Screen("aaaaa\r\nbbbbb\r\nccccc\x1b[2;3HX\x1b[1;1H\x1b[K\x1b[3;2H\x1b[1K");
        Assert.Equal(["", "bbXbb", "  ccc", "", ""], s.Snapshot().Lines);
        s.Feed("\x1b[2J"u8);
        Assert.All(s.Snapshot().Lines, l => Assert.Equal("", l));
        s.Feed("\x1b[5;20Hz\x1b[A\x1b[3Dy"u8);                                  // ganz unten rechts, eins hoch, drei zurueck
        Assert.Equal("                y", s.Snapshot().Lines[3]);
    }

    [Fact]
    public void A_long_line_wraps_on_screen_and_comes_back_as_one_line_in_the_log()
    {
        var s = Screen("0123456789abcdefghijKLMNO\r\n", cols: 20);
        Assert.Equal("0123456789abcdefghij", s.Snapshot().Lines[0]);
        Assert.Equal("KLMNO", s.Snapshot().Lines[1]);
        Assert.Equal(["0123456789abcdefghijKLMNO"], s.ReadLog(0, 10).Lines);
    }

    [Fact]
    public void A_scroll_region_scrolls_only_its_lines_like_less_and_vim_do()
    {
        var s = Screen("kopf\r\n1\r\n2\r\n3\r\nfuss", rows: 5);
        s.Feed("\x1b[2;4r\x1b[4;1H\nneu"u8);                                     // Bereich Zeile 2 bis 4, unten ein Zeilenvorschub
        Assert.Equal(["kopf", "2", "3", "neu", "fuss"], s.Snapshot().Lines);
        s.Feed("\x1b[2;1H\x1bMoben"u8);                                         // oben im Bereich zurueck: rollt nach unten
        Assert.Equal(["kopf", "oben", "2", "3", "fuss"], s.Snapshot().Lines);
    }

    [Fact]
    public void A_full_screen_program_uses_the_alternate_screen_and_the_shell_is_back_afterwards()
    {
        var s = Screen("$ htop\r\n");
        s.Feed(Encoding.UTF8.GetBytes("\x1b[?1049h\x1b[?1h\x1b[H\x1b[2J\x1b[1;1H  CPU[\x1b(0qqq\x1b(B 12%]\x1b[2;1H\x1b(0lqk\x1b(B\r\n\x1b[5;1HF10Quit"));
        var snap = s.Snapshot();
        Assert.True(snap.Alternate);
        Assert.Equal("  CPU[─── 12%]", snap.Lines[0]);
        Assert.Equal("┌─┐", snap.Lines[1]);
        Assert.Equal("F10Quit", snap.Lines[4]);
        Assert.True(s.AppCursor);
        Assert.Equal(["$ htop"], s.ReadLog(0, 10).Lines);                    // der Vollbildschirm schreibt nichts in den Verlauf
        s.Feed("\x1b[?1l\x1b[?1049l$ "u8);
        snap = s.Snapshot();
        Assert.False(snap.Alternate);
        Assert.False(s.AppCursor);
        Assert.Equal("$ htop", snap.Lines[0]);                                 // der normale Bildschirm ist wieder da
        Assert.Equal((2, 3), (snap.CursorRow, snap.CursorCol));
    }

    [Fact]
    public void Insert_delete_and_wide_characters_keep_the_columns_right()
    {
        var s = Screen("abcdef\x1b[1;3H\x1b[2@\x1b[1;1H\x1b[P");
        Assert.Equal("b  cdef", s.Snapshot().Lines[0]);
        s.Feed("\r\n日本x\x1b[2;3H"u8);                                          // zwei breite Zeichen belegen vier Spalten
        Assert.Equal("日本x", s.Snapshot().Lines[1]);
        Assert.Equal((2, 3), (s.Snapshot().CursorRow, s.Snapshot().CursorCol));
        s.Feed("\x1b[2;1H\x1b[L"u8);                                            // Zeile einfuegen schiebt nach unten
        Assert.Equal("", s.Snapshot().Lines[1]);
        Assert.Equal("日本x", s.Snapshot().Lines[2]);
    }

    [Fact]
    public void The_ring_keeps_the_last_2000_lines_and_says_how_many_fell_out()
    {
        var s = new TerminalScreen(20, 5);
        for (var i = 0; i < 2100; i++) s.Feed(Encoding.UTF8.GetBytes($"zeile {i}\r\n"));
        var all = s.ReadLog(0, 5000);
        Assert.Equal(TerminalScreen.MaxLog, all.Lines.Length);
        Assert.Equal(100, all.Skipped);
        Assert.Equal("zeile 100", all.Lines[0]);
        var last = s.ReadLog(s.LogEnd - 3, 3);
        Assert.Equal(["zeile 2097", "zeile 2098", "zeile 2099"], last.Lines);
        Assert.Equal(["zeile 2099"], s.ReadLog(0, 1).Lines);                   // hoechstens so viele, die neuesten
    }

    [Fact]
    public void Resize_keeps_the_top_left_and_moves_the_cursor_inside()
    {
        var s = Screen("eins\r\nzwei\r\ndrei\r\nvier", cols: 20, rows: 5);
        s.Resize(3, 2);
        var snap = s.Snapshot();
        Assert.Equal(["ein", "zwe"], snap.Lines);
        Assert.Equal((2, 3), (snap.CursorRow, snap.CursorCol));
    }

    [Theory]
    [InlineData("[sudo] password for tester: ", true)]
    [InlineData("Password:", true)]
    [InlineData("[sudo] Passwort für tester:", true)]
    [InlineData("Enter passphrase for key '/home/u/.ssh/id_ed25519': ", true)]
    [InlineData("tester@srv's password: ", true)]
    [InlineData("Verification code: ", true)]
    [InlineData("Enter PIN for 'token': ", true)]
    [InlineData("$ ls", false)]
    [InlineData("password: ok, changed", false)]
    [InlineData("passwd: password updated successfully", false)]
    [InlineData("tester@srv:~$ ", false)]
    public void A_password_prompt_is_recognised_on_the_last_line(string line, bool prompt)
    {
        Assert.Equal(prompt, TerminalScreen.LooksLikePasswordPrompt(line.TrimEnd()));
        var s = Screen("ausgabe\r\n" + line, cols: 80);
        Assert.Equal(prompt, s.PasswordPrompt);
        Assert.Equal(prompt, s.Snapshot().PasswordPrompt);
    }

    [Fact]
    public void After_the_prompt_is_answered_the_screen_is_no_longer_a_prompt()
    {
        var s = Screen("[sudo] password for tester: ", cols: 80);
        Assert.True(s.PasswordPrompt);
        s.Feed("\r\nok\r\n$ "u8);
        Assert.False(s.PasswordPrompt);
    }

    [Fact]
    public async Task A_waiter_wakes_up_on_new_output()
    {
        var s = new TerminalScreen(20, 5);
        var v = s.Version;
        var wait = s.WaitForChangeAsync(v, TestContext.Current.CancellationToken);
        Assert.False(wait.IsCompleted);
        s.Feed("x"u8);
        await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(s.Version > v);
    }

    [Fact]
    public void A_private_key_over_many_terminal_lines_is_removed_line_by_line_and_the_rows_keep_their_place()
    {
        var lines = new[] { "$ cat key", "-----BEGIN OPENSSH PRIVATE KEY-----", "b3BlbnNzaC1rZXktdjEAAAAA", "AAAAB3NzaC1", "-----END OPENSSH PRIVATE KEY-----", "$ ls" };
        var clean = JulOS.Backend.Logic.McpRedact.Lines(lines);
        Assert.Equal(lines.Length, clean.Length);
        Assert.Equal("$ cat key", clean[0]);
        Assert.Equal(JulOS.Backend.Logic.McpRedact.Mark, JulOS.Backend.Logic.McpRedact.Clean(clean[1]));
        Assert.All(clean[2..5], l => Assert.Equal(JulOS.Backend.Logic.McpRedact.Mark, l));
        Assert.Equal("$ ls", clean[5]);
    }

    [Theory]
    [InlineData("Enter", false, "\r")]
    [InlineData("tab", false, "\t")]
    [InlineData("Esc", false, "\x1b")]
    [InlineData("Ctrl+C", false, "\x03")]
    [InlineData("ctrl-d", false, "\x04")]
    [InlineData("Backspace", false, "\x7f")]
    [InlineData("Up", false, "\x1b[A")]
    [InlineData("Up", true, "\x1bOA")]
    [InlineData("End", true, "\x1bOF")]
    [InlineData("PageDown", false, "\x1b[6~")]
    [InlineData("F10", false, "\x1b[21~")]
    [InlineData("Alt+x", false, "\x1bx")]
    [InlineData("Shift+Tab", false, "\x1b[Z")]
    public void Named_keys_send_what_xterm_sends(string name, bool appCursor, string bytes) => Assert.Equal(bytes, TerminalKeys.Bytes(name, appCursor));

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("rm -rf /")]
    [InlineData("Ctrl+Ä")]
    public void Unknown_keys_are_refused(string name) => Assert.Null(TerminalKeys.Bytes(name));
}
