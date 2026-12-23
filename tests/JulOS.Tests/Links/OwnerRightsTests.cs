using Base.Data;
using System.Net;
using System.Text.Json;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;

namespace JulOS.Tests.Links;

/// <summary>
/// Who gives an app which right on the consent page (decision 123): only the owner of the centre gives the strong rights (<c>agent</c>, <c>hosts</c>, <c>vault</c>, <c>aihost</c>, <c>google</c>, <c>updates</c>) and <c>ai</c>; another administrator connects an app and gives it
/// every other right. The refusal is the one of the owner-only <c>signin</c> rule: the exchange ends with no key and no link. Every person and app here is made up (SEC-06).
/// </summary>
public class OwnerRightsTests
{
    private static readonly string[] OwnerOnly = ["agent", "hosts", "vault", "aihost", "google", "updates", "ai"];

    private static string Str(JsonElement e, params string[] path) { foreach (var p in path) e = e.GetProperty(p); return e.GetString()!; }

    /// <summary>The made-up member of the install made an administrator who is not the owner (the owner is pinned to somebody else).</summary>
    private static async Task<LinksHost> HostAsync()
    {
        var h = await LinksHost.StartAsync();
        await h.Centre.Data.ExecAsync("update users set roles = array['admin'] where id = $1", CancellationToken.None, OldInstall.MemberId);
        return h;
    }

    /// <summary>One consent without the sign-in addresses: the person ticks these rights; the code, or null when the page did not move on, and the exchange's status.</summary>
    private static async Task<(string? Code, HttpStatusCode? Exchange, JsonElement Body)> ConsentAsync(LinksHost h, string session, Guid person, params string[] rights)
    {
        var p = LinksHost.Pkce.New();
        var (_, code) = await h.AllowAsync(LinksHost.ConnectUrl(p, string.Join(',', rights), signin: false), session, person, rights);
        if (code is null) return (null, null, default);
        var (status, body) = await h.ExchangeAsync(code, p);
        return (code, status, body);
    }

    [Fact]
    public async Task The_set_of_owner_only_rights_is_the_strong_ones_and_ai_and_each_has_its_text()
    {
        Assert.Equal(OwnerOnly.Order(), LinkRules.OwnerOnly.Order());
        foreach (var scope in LinkRules.Scopes.Select(s => s.Key).Where(StoreRules.IsStrong)) Assert.True(LinkRules.IsOwnerOnly(scope), scope);
        foreach (var plain in new[] { "signin", "tools", "notify", "install", "report" }) Assert.False(LinkRules.IsOwnerOnly(plain), plain);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("hosts")]
    [InlineData("vault")]
    [InlineData("aihost")]
    [InlineData("google")]
    [InlineData("ai")]
    public async Task An_administrator_who_is_not_the_owner_cannot_give_an_owner_only_right_at_the_consent_and_the_exchange_makes_no_key(string right)
    {
        await using var h = await HostAsync();
        var (code, exchange, _) = await ConsentAsync(h, h.Member, OldInstall.MemberId, "tools", right);
        Assert.NotNull(code);          // the page took the tick: the person may connect apps
        Assert.NotEqual(HttpStatusCode.OK, exchange);
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where key_hash is not null"));
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
        Assert.Empty(h.Ai.Entries);          // the AI app was never asked for an entry
    }

    [Fact]
    public async Task An_administrator_who_is_not_the_owner_may_still_give_tools_and_notify_and_the_owner_gives_every_right()
    {
        await using var h = await HostAsync();
        var (code, exchange, body) = await ConsentAsync(h, h.Member, OldInstall.MemberId, "tools", "notify");
        Assert.NotNull(code);
        Assert.Equal(HttpStatusCode.OK, exchange);
        Assert.Equal(["notify", "tools"], body.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).Order().ToArray());
        // signin stays the owner's too (decision 18): the same refusal as before, with no key
        var p = LinksHost.Pkce.New();
        var (_, signinCode) = await h.AllowAsync(LinksHost.ConnectUrl(p, "signin,tools", app: "Other", ret: "https://other.example.com/connect/back"), h.Member, OldInstall.MemberId, "signin", "tools");
        if (signinCode is not null) Assert.NotEqual(HttpStatusCode.OK, (await h.ExchangeAsync(signinCode, p, "https://other.example.com/connect/back")).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where key_hash is not null"));
    }

    [Fact]
    public async Task The_owner_gives_every_owner_only_right_and_the_others_with_it()
    {
        await using var h = await HostAsync();
        var all = new[] { "signin", "tools", "notify", "ai", "vault", "hosts", "agent", "aihost", "google" };
        var answer = await h.ConnectAsync(string.Join(',', all));
        Assert.Equal(all.Order(), answer.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).Order().ToArray());
        Assert.StartsWith("cak_", Str(answer, "key"));
        Assert.Single(h.Ai.Entries);
        // and each one alone, for a second app of the owner
        foreach (var right in OwnerOnly)
        {
            var app = await h.ConnectAsync("tools," + right);
            Assert.Contains(right, app.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()));
        }
    }

    [Fact]
    public async Task A_reconnect_by_another_administrator_that_adds_no_owner_only_right_keeps_what_the_owner_gave()
    {
        await using var h = await HostAsync();
        var first = await h.ConnectAsync("tools,hosts");          // the owner gives hosts
        Assert.Contains("hosts", first.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()));
        // the member reconnects the same app and asks for tools alone: nothing owner-only is added, so it goes through and the owner's right stays
        var (code, exchange, body) = await ConsentAsync(h, h.Member, OldInstall.MemberId, "tools");
        Assert.NotNull(code);
        Assert.Equal(HttpStatusCode.OK, exchange);
        Assert.Contains("hosts", body.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()));
        // asking for a right it did not hold is still the owner's
        var (_, again, _) = await ConsentAsync(h, h.Member, OldInstall.MemberId, "tools", "agent");
        Assert.NotEqual(HttpStatusCode.OK, again);
        Assert.DoesNotContain("agent", await h.Centre.Data.ScalarAsync<string[]>("select scopes from connected_apps where key_hash is not null", CancellationToken.None) ?? []);
    }

    [Fact]
    public async Task An_install_code_the_owner_made_and_the_store_still_carry_the_strong_rights_without_a_consent()
    {
        await using var h = await HostAsync();
        var code = await h.NewCodeAsync(LinksHost.CodeForm(scopes: "signin,tools,hosts,agent,vault,ai"));
        var (status, body) = await h.InstallAsync(code);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { "agent", "ai", "hosts", "report", "signin", "tools", "vault" }, body.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).Order().ToArray());
    }
}
