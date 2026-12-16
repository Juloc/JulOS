using System.Net;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Links;

namespace JulOS.Tests.Store;

/// <summary>
/// The install of the AI app by the store (decision 113): it makes the app THE AI app (<c>tools.ai_origin</c>) in the transaction of its install, with the right <c>aihost</c> and not <c>ai</c>; the right is the store's alone (a code of the owner's hand, a request
/// that is not the store's and a grant on the consent page make nothing of it). Every address and code here is made up (SEC-06).
/// </summary>
public class AiOneClickTests
{
    private const string AiPage = "/store/ai/install", AiOrigin = "https://ai.example.com";

    private static async Task<StoreHost> HostAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", true, "home", 0, null));
        return h;
    }

    private static async Task<string> InstallAiAsync(StoreHost h, string host = "ai.example.com")
    {
        StoreHost.JobIdOf(await h.PostAsync(AiPage, ("host", host), ("reach", "home")));
        return h.SentCode();
    }

    [Fact]
    public async Task The_store_install_of_the_AI_app_makes_it_the_AI_app_gives_it_no_entry_at_itself_and_writes_one_line_without_a_code()
    {
        await using var h = await HostAsync();
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
        var code = await InstallAiAsync(h);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and by_store and 'aihost' = any(scopes) and not 'ai' = any(scopes)", LinkRules.Hash(code)));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));          // the code alone makes nothing

        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(code, AiOrigin)).Status);
        Assert.Equal(AiOrigin, await h.Links.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'tools.ai_origin'"));
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = $1", AiOrigin);
        Assert.Equal(["aihost", "notify", "report", "signin", "tools"], scopes.Order());
        Assert.Empty(h.Links.Ai.Entries);          // no entry was made at the AI app for the AI app itself
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'tools.ai_origin' and detail like '%https://ai.example.com%' and detail like '%by the store install%'"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where detail like '%jos_inst_%' or detail like '%cak_%'"));
    }

    [Fact]
    public async Task A_second_install_of_the_AI_app_at_the_same_address_is_not_refused_as_own_and_replaces_the_link()
    {
        await using var h = await HostAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(await InstallAiAsync(h), AiOrigin)).Status);
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();

        // the address is the AI app's now: the page of the store takes the install again, and so does the exchange
        var second = await InstallAiAsync(h);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and replace and by_store", LinkRules.Hash(second)));
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(second, AiOrigin)).Status);
        Assert.Equal(2L, await h.Links.ScalarAsync<long>("select generation from app_links where origin = $1", AiOrigin));
        Assert.Equal(AiOrigin, await h.Links.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'tools.ai_origin'"));
    }

    [Fact]
    public async Task Any_other_app_still_may_not_take_the_address_of_the_AI_app()
    {
        await using var h = await HostAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(await InstallAiAsync(h), AiOrigin)).Status);
        var refused = await h.PostAsync("/store/todo/install", ("host", "ai.example.com"), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);          // the page with the field problem, no redirect to a job
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes where origin = $1 and used_at is null", AiOrigin));
    }

    [Fact]
    public async Task A_code_the_owner_makes_by_hand_never_carries_aihost()
    {
        // the rules: the right is dropped unless the code is the store's
        Assert.Equal(["signin"], LinkRules.Cap(["signin", "aihost"]));
        Assert.Equal(["signin", "aihost"], LinkRules.Cap(["aihost", "signin"], byStore: true));
        Assert.DoesNotContain("aihost", LinkRules.Offered);
        var input = StoreRules.CodeFor("ai", "AI app", AiOrigin, true);
        Assert.Equal(["signin", "tools", "notify", "report", "aihost"], input.Scopes);          // never "ai": that would make an entry at itself
        Assert.DoesNotContain("aihost", LinkRules.CleanInstall(input, new Base.Core.Validator()).Scopes);
        Assert.Contains("aihost", LinkRules.CleanInstall(input, new Base.Core.Validator(), byStore: true).Scopes);
        Assert.Equal(["signin", "tools", "notify", "report", "ai"], StoreRules.CodeFor("todo", "Todo", "https://todo.example.com", true).Scopes);
        Assert.Equal(["signin", "tools", "notify", "report"], StoreRules.CodeFor("todo", "Todo", "https://todo.example.com", false).Scopes);

        // the owner's page: a field scope_aihost is not read, so the code that is made holds only what is offered
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync([.. LinksHost.CodeForm(scopes: "signin,tools"), ("scope_aihost", "1")]);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes where 'aihost' = any(scopes)"));
        Assert.Equal(HttpStatusCode.OK, (await h.InstallAsync(code)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
    }

    [Fact]
    public async Task An_install_request_with_aihost_whose_code_is_not_the_stores_is_refused_and_makes_nothing()
    {
        await using var h = await LinksHost.StartAsync();
        var issuer = await h.StoreAppAsync();
        var code = await h.StoreCodeAsync(issuer, false, AiOrigin, "signin,aihost");          // a row as only a fault or an attacker with the database could write: by_store is false
        var (status, _) = await h.InstallAsync(code, AiOrigin);
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal(0, await h.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
        Assert.Equal(0, await h.CountAsync("select count(*) from connected_apps where origin = $1", AiOrigin));
    }

    [Fact]
    public async Task A_grant_on_the_consent_page_with_aihost_does_not_make_the_app_the_AI_app()
    {
        await using var h = await LinksHost.StartAsync();
        await h.ConnectAsync("signin,tools,aihost");
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where origin = $1 and 'aihost' = any(scopes)", LinksHost.TodoOrigin));
        Assert.Equal(0, await h.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
        Assert.Equal(0, await h.CountAsync("select count(*) from account_audit where event = 'tools.ai_origin'"));
    }
}
