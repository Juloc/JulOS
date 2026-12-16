using System.Net;
using Base.Data;
using System.Text.Json;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;

namespace JulOS.Tests.Links;

/// <summary>
/// The plain right <c>report</c> (decision 132): an app may send JulOS its own error reports. It is known to the consent page and to every install code, never owner-only, and a link without it stays valid. Every person, app and key here is made up (SEC-06).
/// </summary>
public class ReportRightTests
{
    private static string[] Scopes(JsonElement body) => [.. body.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).Order()];

    private static async Task<(string? Code, HttpStatusCode? Exchange, JsonElement Body)> ConsentAsync(LinksHost h, string session, Guid person, string want)
    {
        var p = LinksHost.Pkce.New();
        var (_, code) = await h.AllowAsync(LinksHost.ConnectUrl(p, want, signin: false), session, person, want.Split(','));
        if (code is null) return (null, null, default);
        var (status, body) = await h.ExchangeAsync(code, p);
        return (code, status, body);
    }

    [Fact]
    public void The_right_is_known_plain_and_never_owner_only_and_each_store_code_carries_it()
    {
        Assert.Contains(LinkRules.Report, LinkRules.Scopes.Select(s => s.Key));
        Assert.Contains(LinkRules.Report, LinkRules.Offered);
        Assert.False(LinkRules.IsOwnerOnly(LinkRules.Report));
        Assert.False(StoreRules.IsStrong(LinkRules.Report));
        Assert.Contains(LinkRules.Report, StoreRules.RightsFor("todo", aiOn: false, declared: null));
        Assert.Contains(LinkRules.Report, StoreRules.RightsFor("ai", aiOn: true, declared: null));
        // the docker app's door puts it in the code itself: a plain right is never "pending"
        var (granted, pending) = StoreRules.DoorRights("todo", aiOn: true, declared: ["agent"]);
        Assert.Contains(LinkRules.Report, granted);
        Assert.DoesNotContain(LinkRules.Report, pending);
        Assert.Equal(["signin", "tools", "report"], LinkRules.Cap(["report", "tools", "signin", "bogus"]));
        Assert.Equal(["notify", "report"], LinkRules.WithReport(["notify"]));
        Assert.Equal(["report"], LinkRules.WithReport(["report"]));
    }

    [Fact]
    public async Task A_connect_that_wants_report_passes_and_the_key_holds_it()
    {
        await using var h = await LinksHost.StartAsync();
        var (code, exchange, body) = await ConsentAsync(h, h.Owner, OldInstall.OwnerId, "tools,report");
        Assert.NotNull(code);
        Assert.Equal(HttpStatusCode.OK, exchange);
        Assert.Equal(["report", "tools"], Scopes(body));
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where key_hash is not null and 'report' = any(scopes)"));
    }

    [Fact]
    public async Task An_administrator_who_is_not_the_owner_may_give_report()
    {
        await using var h = await LinksHost.StartAsync();
        await h.Centre.Data.ExecAsync("update users set roles = array['admin'] where id = $1", CancellationToken.None, OldInstall.MemberId);
        var (code, exchange, body) = await ConsentAsync(h, h.Member, OldInstall.MemberId, "tools,report");
        Assert.NotNull(code);
        Assert.Equal(HttpStatusCode.OK, exchange);
        Assert.Equal(["report", "tools"], Scopes(body));
    }

    [Fact]
    public async Task A_link_made_without_report_stays_valid_and_holds_no_report()
    {
        await using var h = await LinksHost.StartAsync();
        var (_, exchange, body) = await ConsentAsync(h, h.Owner, OldInstall.OwnerId, "tools,notify");
        Assert.Equal(HttpStatusCode.OK, exchange);
        Assert.Equal(["notify", "tools"], Scopes(body));
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where 'report' = any(scopes)"));
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where key_hash is not null and revoked_at is null"));
    }

    [Fact]
    public async Task The_install_code_of_the_owner_carries_report_without_a_tick()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();          // the form ticks sign-in and tools only
        var (status, body) = await h.InstallAsync(code);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("report", Scopes(body));
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where key_hash is not null and 'report' = any(scopes)"));
    }
}
