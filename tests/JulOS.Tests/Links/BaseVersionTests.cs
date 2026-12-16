using System.Net;
using JulOS.Links;
using JulOS.Tests.Import;

namespace JulOS.Tests.Links;

/// <summary>
/// The minimum base of a linked app (decision 125, docs/STORE-LINK.md): the SemVer compare as a table, the rule for what an about says, and the consent and install exchanges against a stand-in app. Every origin is made up (SEC-06).
/// </summary>
public class BaseVersionTests
{
    private const string TodoAbout = "todo.example.com";

    [Theory]
    [InlineData("2.0.1-dev.9", "2.0.1-dev.38", -1)]
    [InlineData("2.0.1-dev.38", "2.0.1-dev.38", 0)]
    [InlineData("2.0.1-dev.38", "2.0.1", -1)]
    [InlineData("2.0.1", "2.0.1-dev.38", 1)]
    [InlineData("2.0.1-dev.100", "2.0.1-dev.38", 1)]            // numbers by value, not by text
    [InlineData("2.0.1-dev.38", "2.0.1-dev.38.1", -1)]          // the longer one is higher when the rest is equal
    [InlineData("2.0.1-alpha", "2.0.1-alpha.1", -1)]
    [InlineData("2.0.1-alpha.1", "2.0.1-alpha.beta", -1)]       // a number is below a word
    [InlineData("2.0.1-alpha.beta", "2.0.1-beta", -1)]
    [InlineData("2.0.1-beta.11", "2.0.1-beta.2", 1)]
    [InlineData("2.0.1-rc.1", "2.0.1", -1)]
    [InlineData("2.0.0", "2.0.1-dev.1", -1)]
    [InlineData("2.1.0", "2.0.9", 1)]
    [InlineData("10.0.0", "9.9.9", 1)]
    [InlineData("1.0.0+a", "1.0.0+b", 0)]                       // build metadata is not compared
    [InlineData("1.0.0-x+a", "1.0.0-x", 0)]
    public void The_compare_follows_SemVer_2(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(BaseVersions.Compare(a, b)!.Value));
        Assert.Equal(-expected, Math.Sign(BaseVersions.Compare(b, a)!.Value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2")]
    [InlineData("2.0")]
    [InlineData("2.0.1.4")]
    [InlineData("v2.0.1")]
    [InlineData("02.0.1")]
    [InlineData("2.0.1-")]
    [InlineData("2.0.1-dev..1")]
    [InlineData("2.0.1-dev.01")]
    [InlineData("2.0.1-dev_1")]
    [InlineData("2.0.1+")]
    [InlineData("a.b.c")]
    [InlineData("99999999999999999999.0.0")]
    public void What_is_not_a_version_has_no_order(string? bad)
    {
        Assert.Null(BaseVersions.Compare(bad, "2.0.1"));
        Assert.Null(BaseVersions.Compare("2.0.1", bad));
    }

    [Fact]
    public void The_minimum_is_the_first_base_that_relinks_by_install_json()
    {
        Assert.Equal("2.0.1-dev.38", LinkRules.MinBaseVersion);
        Assert.Equal(LinkRules.MinBaseVersion, BaseVersions.Min);
    }

    [Theory]
    [InlineData("2.0.1-dev.30", true)]
    [InlineData("2.0.1-dev.37", true)]
    [InlineData("1.9.0", true)]
    [InlineData("2.0.1-dev.38", false)]
    [InlineData("2.0.1-dev.39", false)]
    [InlineData("2.0.1", false)]
    [InlineData("3.0.0", false)]
    [InlineData("old", true)]                                    // an about that says a version nobody can read
    [InlineData("", true)]
    public void An_about_with_a_version_below_the_minimum_or_unreadable_is_too_old(string version, bool tooOld) =>
        Assert.Equal(tooOld, BaseVersions.TooOld(new(true, version)));

    [Fact]
    public void An_about_that_could_not_be_read_or_says_no_version_is_not_judged()
    {
        Assert.False(BaseVersions.TooOld(null));                          // not running yet: a fresh install links at its first start
        Assert.False(BaseVersions.TooOld(BaseVersions.Seen.Absent));      // no field
        Assert.True(BaseVersions.TooOld(new(true, null)));                // a field that is not even a text
    }

    [Fact]
    public void The_texts_name_the_minimum()
    {
        foreach (var file in new[] { "de.txt", "en.txt" })
        {
            var line = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JulOS", "Texts", file)).Single(l => l.StartsWith("err.store.base_too_old ", StringComparison.Ordinal));
            Assert.Contains("base " + LinkRules.MinBaseVersion, line);
        }
    }

    // ---- the grant exchange ----

    [Fact]
    public async Task A_consent_from_an_app_that_is_too_old_is_refused_and_leaves_no_key_and_a_later_try_with_a_newer_app_works()
    {
        await using var h = await LinksHost.StartAsync();
        h.Apps.Abouts[TodoAbout] = (HttpStatusCode.OK, """{"id":"todo","baseVersion":"2.0.1-dev.30"}""");
        var p = LinksHost.Pkce.New();
        var url = LinksHost.ConnectUrl(p, "signin,tools");
        var (allowed, code) = await h.AllowAsync(url, h.Owner, OldInstall.OwnerId, "signin", "tools");
        Assert.True(code is not null, allowed.Html);
        var (status, _) = await h.ExchangeAsync(code!, p);
        Assert.Equal(HttpStatusCode.InternalServerError, status);          // the base's answer to a hook that refuses; the exchange is undone
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null", LinksHost.TodoOrigin));
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));

        h.Apps.Abouts[TodoAbout] = (HttpStatusCode.OK, """{"id":"todo","baseVersion":"2.0.1"}""");
        Assert.Equal(HttpStatusCode.OK, (await h.ExchangeAsync(code!, p)).Status);          // the code was not used up: the app updated and asks again
    }

    [Theory]
    [InlineData("""{"id":"todo","baseVersion":"2.0.1-dev.38"}""")]
    [InlineData("""{"id":"todo","baseVersion":"2.0.1"}""")]
    [InlineData("""{"id":"todo","base":"2.0.1"}""")]          // the field as the base's about names it
    [InlineData("""{"id":"todo"}""")]                          // no version field: not judged
    [InlineData("not json")]
    public async Task A_consent_from_an_app_at_or_above_the_minimum_or_one_that_says_nothing_passes(string about)
    {
        await using var h = await LinksHost.StartAsync();
        h.Apps.Abouts[TodoAbout] = (HttpStatusCode.OK, about);
        await h.ConnectAsync("signin,tools");
    }

    [Fact]
    public async Task A_consent_from_an_app_whose_about_is_not_reachable_is_allowed()
    {
        await using var h = await LinksHost.StartAsync();          // the stand-in answers 404 for every app
        await h.ConnectAsync("signin,tools");
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null", LinksHost.TodoOrigin));
    }

    [Fact]
    public async Task An_unreadable_version_field_counts_as_too_old_at_the_consent()
    {
        await using var h = await LinksHost.StartAsync();
        h.Apps.Abouts[TodoAbout] = (HttpStatusCode.OK, """{"id":"todo","baseVersion":"banana"}""");
        var p = LinksHost.Pkce.New();
        var (_, code) = await h.AllowAsync(LinksHost.ConnectUrl(p, "signin,tools"), h.Owner, OldInstall.OwnerId, "signin", "tools");
        Assert.Equal(HttpStatusCode.InternalServerError, (await h.ExchangeAsync(code!, p)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where key_hash is not null"));
    }

    [Fact]
    public async Task An_install_exchange_from_an_app_that_is_too_old_is_refused_cleanly_and_one_that_is_not_reachable_is_linked()
    {
        await using var h = await LinksHost.StartAsync();
        h.Apps.Abouts[TodoAbout] = (HttpStatusCode.OK, """{"id":"todo","baseVersion":"2.0.1-dev.30"}""");
        var refused = await h.InstallAsync(await h.NewCodeAsync());
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);          // the base's refusal, no throw
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where key_hash is not null"));

        h.Apps.Abouts.Remove(TodoAbout);          // a fresh install: the app does not run yet
        Assert.Equal(HttpStatusCode.OK, (await h.InstallAsync(await h.NewCodeAsync())).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null", LinksHost.TodoOrigin));
    }
}
