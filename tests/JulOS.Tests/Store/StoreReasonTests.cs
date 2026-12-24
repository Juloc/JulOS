using System.Net;
using System.Text.Json;
using Base.Data;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>The reason of a failed job (decision 156): the docker app's words in the language of the page, as text only, cut, without anything that looks like a secret; kept with the job. Every value is made up (SEC-06).</summary>
public class StoreReasonTests
{
    private const string En = "No free address range for a new network. Remove networks you do not use.", De = "Kein freier Adressbereich für ein neues Netz. Entferne Netze, die du nicht brauchst.";

    private static async Task<StoreHost> FailedAsync(object? reason)
    {
        var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", ("host", "todo.example.com"), ("reach", "home")));
        var job = h.Docker.Jobs.Values.Single();
        job.Outcome = "failed";
        job.Reason = reason;
        await h.PollAsync();
        return h;
    }

    [Fact]
    public async Task The_reason_stands_on_the_apps_page_in_the_history_and_under_the_failed_key()
    {
        await using var h = await FailedAsync(new { de = De, en = En });
        var app = WebUtility.HtmlDecode((await h.GetAsync("/store/todo/install")).Html);
        Assert.Contains(En, app);
        Assert.DoesNotContain(De, app);
        Assert.Contains(En, WebUtility.HtmlDecode((await h.GetAsync("/store/admin")).Html));
        var keys = WebUtility.HtmlDecode((await h.GetAsync("/store")).Html);
        Assert.Matches("class=\"jk-say\"[^>]*>" + System.Text.RegularExpressions.Regex.Escape(En) + "<", keys);
        var part = WebUtility.HtmlDecode((await h.GetAsync("/store/keys?at=cards")).Html);
        Assert.Contains(En, part);
        // the person's own language wins over the browser's
        await h.Links.Centre.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"') on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, Import.OldInstall.OwnerId);
        Assert.Contains(De, WebUtility.HtmlDecode((await h.GetAsync("/store/todo/install")).Html));
        // it is the row's now, not the docker app's
        h.Docker.Jobs.Clear();
        Assert.Equal(De, await h.Links.Centre.Data.ScalarAsync<string>("select reason_de from store_installs", CancellationToken.None));
    }

    [Fact]
    public async Task Without_a_reason_the_sentence_of_JulOS_stands()
    {
        await using var h = await FailedAsync(null);
        var page = WebUtility.HtmlDecode((await h.GetAsync("/store/todo/install")).Html);
        Assert.DoesNotContain("jk-say\">{", page);
        Assert.Contains("The job failed", page);
    }

    [Fact]
    public async Task A_reason_with_markup_is_text_and_a_very_long_one_is_cut()
    {
        await using var h = await FailedAsync(new { en = "<script>alert(1)</script> " + string.Join(' ', Enumerable.Repeat("word", 2000)) });
        var page = (await h.GetAsync("/store/todo/install")).Html;
        Assert.DoesNotContain("<script>alert(1)", page);
        Assert.Contains("&lt;script&gt;alert(1)", page);
        var kept = await h.Links.Centre.Data.ScalarAsync<string>("select reason_en from store_installs", CancellationToken.None);
        Assert.True(kept!.Length <= StoreRules.MaxReason + 1, kept.Length.ToString());
        Assert.EndsWith("\u2026", kept);
    }

    [Theory]
    [InlineData("Login failed, password=throwaway-value-1")]
    [InlineData("The registry refused: token: abc123")]
    [InlineData("Kennwort: abc")]
    [InlineData("Could not read https://someone:pass-word@git.example.com/x")]
    [InlineData("Authorization: Bearer abcdefgh12345678")]
    [InlineData("Refused key cak_throwaway-000000000001")]
    [InlineData("Refused 0123456789abcdef0123456789abcdef01234567")]
    public void What_looks_like_a_secret_is_not_shown(string text) => Assert.Null(StoreRules.ReasonText(text));

    [Theory]
    [InlineData("No free address range for a new network.")]
    [InlineData("Kein freier Adressbereich: Docker hat alle Netze vergeben.")]
    [InlineData("Port 8080 is taken by another program.")]
    [InlineData("Die Speicherplatzbegrenzungseinstellungen lassen das nicht zu.")]
    public void A_plain_sentence_stays_as_it_is(string text) => Assert.Equal(text, StoreRules.ReasonText(text));

    [Fact]
    public void Control_and_invisible_characters_are_taken_out_and_an_odd_form_is_none()
    {
        Assert.Equal("a b c", StoreRules.ReasonText("a\r\n\tb\u0007\u202E c"));
        Assert.Null(StoreRules.ReasonText("  \n "));
        foreach (var odd in new[] { "{}", """{"reason":"text"}""", """{"reason":{"de":5}}""", """{"reason":null}""", """{"reason":[]}""" })
            Assert.Null(DockerSession.ReasonOf(JsonDocument.Parse(odd).RootElement));
    }
}
