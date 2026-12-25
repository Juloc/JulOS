using System.Net;
using System.Text.Json;
using Base.Data;
using JulOS.Tests.Import;

namespace JulOS.Tests.Links;

/// <summary>
/// A right JulOS cannot give now is left out and named instead of failing the whole connect (base decision 1057): <c>ai</c> while no AI app is connected, <c>signin</c> while the sign-in centre has no address. Rights never grow by it, a right the key already
/// holds stays on a reconnect, and nothing is half made.
/// </summary>
public class LinkMissingRightsTests
{
    private static Task NoAddressAsync(LinksHost h) => h.Centre.Data.ExecAsync("delete from instance_settings where key = 'oidc.issuer'", CancellationToken.None);

    private static string[] Scopes(JsonElement body) => [.. body.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!).Order()];

    private static string[] Missing(JsonElement body) => body.TryGetProperty("missing", out var list) ? [.. list.EnumerateArray().Select(m => m.GetProperty("scope").GetString() + ":" + m.GetProperty("code").GetString()).Order()] : [];

    private static bool Has(JsonElement body, string name) => body.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    [Fact]
    public async Task Without_an_AI_app_the_rest_is_given_and_ai_is_named_even_when_the_post_claims_it()
    {
        await using var h = await LinksHost.StartAsync();
        h.Ai.Connected = false;
        var page = (await h.GetAsync(LinksHost.ConnectUrl(LinksHost.Pkce.New(), "signin,ai,tools"), h.Owner)).Html;
        Assert.Contains("No AI app is connected.", page);

        var body = await h.ConnectAsync("signin,ai,tools");          // the post ticks all three, "ai" too

        Assert.Equal(["signin", "tools"], Scopes(body));
        Assert.Equal(["ai:no_ai"], Missing(body));
        Assert.True(Has(body, "signin"));
        Assert.False(Has(body, "ai"));
        Assert.Empty(h.Ai.Entries);
        Assert.DoesNotContain("ai", await h.ScalarAsync<string[]>("select scopes from connected_apps where origin = $1", LinksHost.TodoOrigin));
    }

    [Fact]
    public async Task Without_an_address_and_without_an_AI_app_only_the_others_are_given_and_both_are_named()
    {
        await using var h = await LinksHost.StartAsync();
        h.Ai.Connected = false;
        await NoAddressAsync(h);
        var clients = await h.CountAsync("select count(*) from oidc_apps");

        var body = await h.ConnectAsync("signin,ai,tools");

        Assert.Equal(["tools"], Scopes(body));
        Assert.Equal(["ai:no_ai", "signin:no_address"], Missing(body));
        Assert.False(Has(body, "signin"));
        Assert.False(Has(body, "ai"));
        Assert.Equal(clients, await h.CountAsync("select count(*) from oidc_apps"));
        Assert.Empty(h.Ai.Entries);
    }

    [Fact]
    public async Task When_nothing_can_be_given_no_key_and_no_row_are_made()
    {
        await using var h = await LinksHost.StartAsync();
        h.Ai.Connected = false;
        await NoAddressAsync(h);
        var p = LinksHost.Pkce.New();
        var url = LinksHost.ConnectUrl(p, "signin,ai");

        var (allowed, code) = await h.AllowAsync(url, h.Owner, OldInstall.OwnerId, "signin", "ai");

        Assert.Null(code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, allowed.Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where origin = $1", LinksHost.TodoOrigin));
        Assert.Empty(h.Ai.Entries);
    }

    [Fact]
    public async Task A_reconnect_keeps_the_held_rights_and_leaves_out_what_cannot_be_made_now_with_nothing_half_made()
    {
        await using var h = await LinksHost.StartAsync();
        var first = await h.ConnectAsync("signin,ai,tools");
        var entry = Assert.Single(h.Ai.Entries).Key;
        var secret = await h.ScalarAsync<string>("select string_agg(secret_hash, ',' order by secret_hash) from oidc_apps");
        h.Ai.Connected = false;
        await NoAddressAsync(h);

        var body = await h.ConnectAsync("signin,ai,tools");

        Assert.Equal(Scopes(first), Scopes(body));          // nothing gained and nothing taken
        Assert.Empty(Missing(body));
        Assert.False(Has(body, "signin"));
        Assert.False(Has(body, "ai"));
        Assert.Equal(entry, Assert.Single(h.Ai.Entries).Key);
        Assert.Equal(entry, await h.ScalarAsync<Guid>("select ai_remote_id from app_links"));
        Assert.Equal(secret, await h.ScalarAsync<string>("select string_agg(secret_hash, ',' order by secret_hash) from oidc_apps"));
        Assert.Equal(0, await h.CountAsync("select count(*) from ai_entries_pending"));
        Assert.Equal(1, await h.CountAsync("select count(*) from account_audit where event = 'connect.left_out' and detail like '%rights=signin,ai'"));
    }

    [Fact]
    public async Task An_install_code_installs_the_rest_and_names_what_it_left_out()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync(LinksHost.CodeForm(scopes: "signin,tools,ai"));
        h.Ai.Connected = false;

        var (status, body) = await h.InstallAsync(code);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["ai:no_ai"], Missing(body));
        Assert.DoesNotContain("ai", Scopes(body));
        Assert.Empty(h.Ai.Entries);
    }
}
