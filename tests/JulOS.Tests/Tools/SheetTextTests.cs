using System.Net;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>What the sheet of an approval shows of the AI app's text (TOOLS-02): no zero-width or bidi marks, no white-space padding, a long text cut with a visible mark. The pure part, and the sheet itself.</summary>
public class SheetTextTests
{
    [Theory]
    [InlineData("a​b", "ab")]                                         // zero-width space
    [InlineData("a‮b‬", "ab")]                                   // right-to-left override and its end
    [InlineData("⁦x⁩", "x")]                                     // isolates
    [InlineData("﻿hello­", "hello")]                             // byte order mark, soft hyphen
    [InlineData("aㅤb", "ab")]                                         // a filler that draws nothing
    [InlineData("a\0b\u0007c", "abc")]                                     // control characters
    [InlineData("a    b\t\tc", "a b c")]                                    // runs of white space
    [InlineData("   lead and trail   ", "lead and trail")]
    [InlineData("a\n\n\n\n\nb", "a\nb")]                                   // a run with a line break is one line break
    [InlineData("a \r\n \u2028 b", "a\nb")]
    [InlineData("grüße 日本 \U0001F600", "grüße 日本 \U0001F600")]           // letters and emoji stay
    public void Clean_removes_what_hides_and_collapses_what_pads(string raw, string clean) => Assert.Equal(clean, SheetText.Clean(raw));

    [Fact]
    public void Nothing_is_nothing()
    {
        Assert.Equal("", SheetText.Clean(null));
        Assert.Equal("", SheetText.Clean(""));
        Assert.Equal("", SheetText.Clean(" ​ \n "));
        Assert.Equal("", SheetText.Show(null));
    }

    [Fact]
    public void A_payload_behind_thousands_of_spaces_is_next_to_the_start()
    {
        var shown = SheetText.Clean("{\"title\":\"harmless\"," + new string(' ', 5000) + "\"run\":\"rm -rf\"}");
        Assert.Equal("{\"title\":\"harmless\", \"run\":\"rm -rf\"}", shown);
    }

    [Fact]
    public void A_long_text_is_cut_with_a_mark_that_says_how_much_is_left()
    {
        var (shown, hidden) = SheetText.Cut(new string('x', 650), SheetText.ValueLimit);
        Assert.Equal(600, shown.Length);
        Assert.Equal(50, hidden);
        Assert.Equal("… +50", SheetText.Mark(hidden));
        Assert.Equal(new string('x', 600) + "… +50", SheetText.Show(new string('x', 650), 600));
        Assert.Equal(("short", 0), SheetText.Cut("short", 600));
        Assert.Equal("short", SheetText.Show("short"));
        Assert.Equal(new string('y', 600), SheetText.Show(new string('y', 600), 600));          // exactly the limit is not cut
    }

    [Fact]
    public void A_cut_never_leaves_half_a_surrogate_pair()
    {
        var text = new string('a', 599) + "\U0001F600" + "tail";
        var (shown, hidden) = SheetText.Cut(text, 600);
        Assert.Equal(new string('a', 599), shown);
        Assert.Equal(text.Length - 599, hidden);
        Assert.True(shown.All(c => !char.IsSurrogate(c)));
    }

    [Fact]
    public async Task The_sheet_shows_the_cleaned_and_cut_text_while_the_fingerprint_is_of_the_real_values()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var tail = new string('z', 900);
        // the marks are real characters in the body (not escapes), as an AI app that writes UTF-8 sends them
        var arguments = "{\"title\":\"ab\u202Ecd\u200Bef\"," + new string(' ', 4000) + "\"body\":\"" + tail + "\"}";
        var body = "{\"sub\":\"" + OldInstall.MemberSub + "\",\"app\":\"" + h.AppAddress + "\",\"kind\":\"agent\",\"tool\":\"save_item\",\"danger\":\"routine\",\"title\":\"Add an entry\",\"arguments\":" + arguments + "}";
        var made = await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, body);
        Assert.Equal(HttpStatusCode.Created, made.Status);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);

        Assert.DoesNotContain("‮", sheet);
        Assert.DoesNotContain("​", sheet);
        Assert.Contains("abcdef", sheet);
        Assert.DoesNotContain(new string(' ', 50), sheet);                                  // no padding
        Assert.Contains("… +", sheet);                                                     // the cut is marked
        Assert.Contains("Show everything", sheet);                                         // and the whole text is there to open
        Assert.Contains(tail, sheet);
        var echoed = System.Text.RegularExpressions.Regex.Match(sheet, "name=\"fingerprint\" value=\"([^\"]*)\"").Groups[1].Value;
        Assert.Equal(ToolsHost.Fingerprint(arguments), echoed);                            // the real bytes: padding and marks are part of what is allowed
        Assert.Equal(echoed, await h.FingerprintOfAsync(id));
        // the person can still allow it
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", echoed))).Status);
    }
}
