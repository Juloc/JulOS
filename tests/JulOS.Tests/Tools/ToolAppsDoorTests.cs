using System.Net;
using Base.Accounts;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>
/// The list of the apps the AI app may name (decision 113, <c>GET /api/tools/v1/apps</c>): the key of the AI app gets every app that is linked with the right tools and an id of its own, without the AI app itself, by name; any other key is 401. Every address and key
/// here is made up.
/// </summary>
public class ToolAppsDoorTests
{
    private static string[] Names(ToolsHost.Answer a) => [.. a.Body.GetProperty("apps").EnumerateArray().Select(e => e.GetProperty("name").GetString()!)];

    [Fact]
    public async Task The_key_of_the_AI_app_gets_the_linked_apps_by_name_with_their_own_id_and_address()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.Data.ExecAsync("update oidc_apps set enabled = true where id = $1", OldInstall.BlockedAppId);
        await h.LinkAsync(OldInstall.BlockedAppId, "https://alpha.example.com", "alpha");
        var answer = await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(["Blocked App", "Test App"], Names(answer));
        var first = answer.Body.GetProperty("apps")[0];
        Assert.Equal("alpha", first.GetProperty("app").GetString());          // the id the app has itself, the claim "app" of a statement
        Assert.Equal("https://alpha.example.com", first.GetProperty("origin").GetString());
        var second = answer.Body.GetProperty("apps")[1];
        Assert.Equal(ToolsHost.ToolApp, second.GetProperty("app").GetString());
        Assert.Equal(ToolsHost.AppOrigin, second.GetProperty("origin").GetString());
        Assert.Equal(3, first.EnumerateObject().Count());          // app, name, origin: nothing else
    }

    [Fact]
    public async Task The_AI_app_is_not_in_its_own_list()
    {
        await using var h = await ToolsHost.StartAsync();
        // the AI app is linked with the right tools to an app of the centre too (the app of its own sign-in): it is still no target
        await h.Data.ExecAsync("update oidc_apps set enabled = true where id = $1", OldInstall.BlockedAppId);
        var ai = await h.Data.ScalarAsync<Guid>("select id from connected_apps where lower(origin) = lower($1)", ToolsHost.AiOrigin);
        await h.Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, 'ai', $3)", ai, OldInstall.BlockedAppId, ToolsHost.AiOrigin);
        await h.Data.ExecAsync("update connected_apps set client_id = 'ai' where id = $1", ai);
        var answer = await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(["Test App"], Names(answer));
        Assert.DoesNotContain(ToolsHost.AiOrigin, answer.Raw);
    }

    [Fact]
    public async Task With_no_linked_app_the_list_is_empty()
    {
        await using var h = await ToolsHost.StartAsync(link: false);
        var answer = await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Empty(answer.Body.GetProperty("apps").EnumerateArray());
    }

    [Fact]
    public async Task Any_other_key_is_401_and_nothing_is_listed()
    {
        await using var h = await ToolsHost.StartAsync();
        // a linked app with the right tools that is not the AI app: its own key does not open the list
        var key = ConnectRules.NewKey();
        await h.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://other.example.com', 'Other', 'https://other.example.com/back', $2, $3, now(), 'other', $4)",
            Guid.NewGuid(), new[] { "tools", "aihost" }, ConnectRules.Hash(key), OldInstall.IssuerAddress);
        var other = await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null, key: key);
        Assert.Equal(HttpStatusCode.Unauthorized, other.Status);
        Assert.DoesNotContain("apps", other.Raw);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null, key: ConnectRules.NewKey())).Status);
        using var none = await h.Client.GetAsync(ToolPaths.Apps);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        // the AI app's key without the right tools opens nothing either
        await h.Data.ExecAsync("update connected_apps set scopes = $2 where lower(origin) = lower($1)", ToolsHost.AiOrigin, new[] { "aihost" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Get, ToolPaths.Apps, client: null)).Status);
    }

    [Fact]
    public async Task The_discovery_names_the_azp_of_the_AI_apps_statements_only_while_an_AI_app_is_set()
    {
        await using var h = await ToolsHost.StartAsync();
        using (var set = System.Text.Json.JsonDocument.Parse(await h.Client.GetStringAsync("/.well-known/openid-configuration")))
            Assert.Equal(ToolRules.Azp, set.RootElement.GetProperty("julos_ai_azp").GetString());
        await h.Data.ExecAsync("delete from instance_settings where key = 'tools.ai_origin'");
        using var unset = System.Text.Json.JsonDocument.Parse(await h.Client.GetStringAsync("/.well-known/openid-configuration"));
        Assert.False(unset.RootElement.TryGetProperty("julos_ai_azp", out _));
    }
}
