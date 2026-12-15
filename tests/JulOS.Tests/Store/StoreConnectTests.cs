using System.Net;
using Base.Data;
using System.Text.Json;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;

namespace JulOS.Tests.Store;

/// <summary>
/// Connect, Install of a system app, a leftover, the rights an install gives and Open for an app the store did not install (decision 117, docs/STORE-LINK.md): against the stand-in of the docker app, which follows the contract of <c>hubScopes</c>, <c>leftover</c> and
/// <c>connect: true</c>. Every origin, key and code here is made up (SEC-06).
/// </summary>
public class StoreConnectTests
{
    private const string Todo = "/store/todo/install", TodoConnect = "/store/todo/connect";

    private static IReadOnlyList<string> Scopes(string json) => DockerSession.HubScopes(JsonDocument.Parse(json).RootElement);

    // ---- the contract: hubScopes is read tolerantly ----

    [Fact]
    public void The_declared_hub_rights_are_read_tolerantly()
    {
        Assert.Equal(["vault", "agent"], Scopes("""{"hubScopes":["vault","agent"]}"""));
        Assert.Equal(["vault"], Scopes("""{"hubScopes":["vault","vault"]}"""));                       // once each
        Assert.Equal(["vault"], Scopes("""{"hubScopes":["vault","Not Ok","a","x1",5,null,"waytoolongforascopename"]}"""));          // an item of the wrong type or form is left out, the rest stays
        Assert.Empty(Scopes("""{"hubScopes":["aa","bb","cc","dd","ee","ff","gg","hh","ii"]}"""));       // 9 items: a wrong list, none is read
        Assert.Equal(8, Scopes("""{"hubScopes":["aa","bb","cc","dd","ee","ff","gg","hh"]}""").Count);
        Assert.Empty(Scopes("""{"hubScopes":"vault"}"""));                                             // not an array
        Assert.Empty(Scopes("""{"hubScopes":{"vault":true}}"""));
        Assert.Empty(Scopes("""{"id":"todo"}"""));                                                      // absent
    }

    [Fact]
    public async Task A_wrong_hubScopes_or_leftover_of_the_docker_app_never_fails_the_store()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = 5, ["leftover"] = "yes" };
        h.Docker.Extras["notes"] = new() { ["hubScopes"] = new[] { "vault", "BAD" } };
        var page = await h.GetAsync("/store");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Todo", page.Html);
        Assert.Contains("Notes", page.Html);
    }

    // ---- Linked: the live link of the app, whoever made it ----

    [Fact]
    public async Task An_app_the_store_did_not_install_is_linked_when_a_live_link_names_it()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Installed.Add("todo");
        Assert.DoesNotContain("Linked", (await h.GetAsync("/store")).Html);          // installed, nothing links it
        await h.Links.ConnectAsync("signin,tools");          // on the consent page: app id "todo", https://todo.example.com
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
        Assert.Contains("Linked", (await h.GetAsync("/store")).Html);
        await h.Links.Centre.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where origin = 'https://todo.example.com'", CancellationToken.None);
        Assert.DoesNotContain("Linked", (await h.GetAsync("/store")).Html);          // the link ended
    }
}
