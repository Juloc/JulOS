using System.Net;
using System.Text;
using Base.Accounts;
using JulOS.Links;
using JulOS.Tests.Import;
using JulOS.Tests.Store;
using JulOS.Tests.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Links;

/// <summary>
/// The handover of the AI app's key (decision 113, <c>POST /api/ai/v1/handover</c>): the key of the app that holds the right <c>aihost</c>, at the address that is <c>tools.ai_origin</c>, with a link the store made, hands JulOS the key for <c>apps.manage</c>; JulOS seals it
/// and the entries at the AI app find it. A wrong key, a key without the right and an app at another address are 401, a link that is not the store's is 403, a body that is not {"key": 20 to 200 printable characters} is 400, and the key is in no log and no line. Every address and key
/// here is made up (SEC-07 of the rules: nothing real).
/// </summary>
public class AiHandoverTests
{
    private const string Handover = AiPaths.Handover, NewKey = "cak_throwaway-ai-manage-key-0001", OtherKey = "cak_throwaway-ai-manage-key-0002";

    /// <summary>The centre with the AI app connected the way the store's install leaves it: a key with the rights tools and aihost, the setting, and a link of the store (or not).</summary>
    private static async Task<ToolsHost> HostAsync(bool byStore = true, string scopes = "tools,aihost")
    {
        var h = await ToolsHost.StartAsync(link: false);
        await h.Data.ExecAsync("update connected_apps set scopes = $2 where origin = $1", ToolsHost.AiOrigin, scopes.Split(','));
        var id = await h.Data.ScalarAsync<Guid>("select id from connected_apps where origin = $1", ToolsHost.AiOrigin);
        await h.Data.ExecAsync("insert into app_links (connected_app_id, origin, by_store) values ($1, $2, $3)", id, ToolsHost.AiOrigin, byStore);
        return h;
    }

    private static Task<ToolsHost.Answer> SendAsync(ToolsHost h, object? body, string? key = null) => h.SendAsync(HttpMethod.Post, Handover, body, client: null, key: key);

    private static string KeyJson(string key) => "{\"key\":\"" + key + "\"}";

    private static IAiEntries Entries(ToolsHost h) => h.Centre.Kit.App.Services.GetRequiredService<IAiEntries>();

    [Fact]
    public async Task The_handover_is_saved_sealed_and_the_entries_find_the_AI_app_by_it()
    {
        await using var h = await HostAsync();
        Assert.Null(await Entries(h).BaseAsync(CancellationToken.None));          // before: no connection with apps.manage, so no entry can be made
        var answer = await SendAsync(h, KeyJson(NewKey));
        Assert.Equal(HttpStatusCode.NoContent, answer.Status);
        Assert.Equal(ToolsHost.AiOrigin, await Entries(h).BaseAsync(CancellationToken.None));
        var saved = await h.Centre.Kit.App.Services.GetRequiredService<AppConnections>().GetAsync(ToolsHost.AiOrigin, CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal(NewKey, saved!.Key);
        Assert.Equal(["apps.manage"], saved.Scopes);
        Assert.Equal(ToolsHost.AiOrigin, saved.Base);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_connections where origin = $1 and kind = 'app' and name = 'The AI app' and key_sealed is not null and key_sealed not like '%' || $2 || '%'", ToolsHost.AiOrigin, NewKey));          // sealed, not the clear key
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'ai.handover' and detail = $1", ToolsHost.AiOrigin));
    }

    [Fact]
    public async Task Nothing_of_the_key_is_in_the_history_the_tool_audit_or_any_answer()
    {
        await using var h = await HostAsync();
        var answer = await SendAsync(h, KeyJson(NewKey));
        Assert.DoesNotContain(NewKey, answer.Raw);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from account_audit where detail like '%' || $1 || '%' or event like '%' || $1 || '%'", NewKey));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_audit where tool like '%' || $1 || '%' or app like '%' || $1 || '%' or client_name like '%' || $1 || '%' or result like '%' || $1 || '%'", NewKey));
        // the refusals do not carry it either
        var bad = await SendAsync(h, "{\"key\":\"" + NewKey[..10] + "\"}");
        Assert.DoesNotContain(NewKey, bad.Raw);
    }

    [Fact]
    public async Task Sending_again_replaces_the_key()
    {
        await using var h = await HostAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(h, KeyJson(NewKey))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(h, KeyJson(OtherKey))).Status);
        Assert.Equal(OtherKey, (await h.Centre.Kit.App.Services.GetRequiredService<AppConnections>().GetAsync(ToolsHost.AiOrigin, CancellationToken.None))!.Key);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_connections where origin = $1", ToolsHost.AiOrigin));
    }

    [Fact]
    public async Task A_wrong_key_or_none_is_401_in_the_form_of_the_door()
    {
        await using var h = await HostAsync();
        var wrong = await SendAsync(h, KeyJson(NewKey), key: ConnectRules.NewKey());
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.Status);
        Assert.Equal("unauthorized", wrong.Code);
        using var request = new HttpRequestMessage(HttpMethod.Post, Handover) { Content = new StringContent(KeyJson(NewKey), Encoding.UTF8, "application/json") };
        using var none = await h.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Contains("\"code\":\"unauthorized\"", await none.Content.ReadAsStringAsync());
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_connections"));
    }

    [Fact]
    public async Task A_key_without_the_right_aihost_is_401_and_so_is_one_at_another_address()
    {
        await using (var h = await HostAsync(scopes: "tools"))
        {
            var answer = await SendAsync(h, KeyJson(NewKey));
            Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
            Assert.Equal("unauthorized", answer.Code);
            Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_connections"));
        }
        // an app with the right aihost that is not the app at tools.ai_origin (a consent may hold the word) gets nothing
        await using (var h = await HostAsync())
        {
            await h.Data.ExecAsync("update instance_settings set value = to_jsonb($1::text) where key = 'tools.ai_origin'", "https://other-ai.example.com");
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(h, KeyJson(NewKey))).Status);
            Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_connections"));
        }
    }

    [Fact]
    public async Task A_link_that_is_not_the_stores_is_403_not_store_install()
    {
        await using var h = await HostAsync(byStore: false);
        var answer = await SendAsync(h, KeyJson(NewKey));
        Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
        Assert.Equal("not_store_install", answer.Code);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_connections"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'ai.handover'"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"key\":5}")]
    [InlineData("{\"key\":null}")]
    [InlineData("{\"key\":\"too-short-012345678\"}")]          // 19 characters
    [InlineData("{\"key\":\"with a space in it 123456\"}")]
    [InlineData("{\"key\":\"line\\nbreak-in-the-key-0123456\"}")]
    public async Task A_body_that_is_not_a_key_of_20_to_200_printable_characters_is_400_bad_request(string body)
    {
        await using var h = await HostAsync();
        var answer = await h.SendAsync(HttpMethod.Post, Handover, body.Length == 0 ? "" : body, client: null);
        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Equal("bad_request", answer.Code);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_connections"));
    }

    [Fact]
    public async Task The_edges_of_the_length_and_a_body_over_2_KB()
    {
        await using var h = await HostAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(h, KeyJson(new string('k', AiHandover.MinKey - 1)))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(h, KeyJson(new string('k', AiHandover.MinKey)))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(h, KeyJson(new string('k', AiHandover.MaxKey)))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(h, KeyJson(new string('k', AiHandover.MaxKey + 1)))).Status);
        var large = await SendAsync(h, KeyJson(new string('k', AiPaths.BodyCap + 10)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.Status);
        Assert.Equal("request_too_large", large.Code);
    }

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps_under_the_prefix()
    {
        await using var h = await HostAsync();
        var mapped = h.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(AiPaths.Prefix))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        Assert.Equal(AiPaths.RawDoors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList(), mapped);
        Assert.All(AiPaths.RawDoors, d => Assert.Equal(Base.Web.DoorProof.Bearer, d.Proof));
    }

    [Fact]
    public async Task The_whole_way_the_store_installs_the_AI_app_it_hands_over_its_key_and_the_entries_work()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", true, "home", 0, null));
        StoreHost.JobIdOf(await h.PostAsync("/store/ai/install", ("host", "ai.example.com"), ("reach", "home")));
        var (status, body) = await h.Links.InstallAsync(h.SentCode(), "https://ai.example.com");
        Assert.Equal(HttpStatusCode.OK, status);
        var key = body.GetProperty("key").GetString()!;          // the AI app's connect key: it holds aihost, so only it opens the door

        using var request = new HttpRequestMessage(HttpMethod.Post, Handover) { Content = new StringContent(KeyJson(NewKey), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        using var response = await h.Links.Centre.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_connections where origin = 'https://ai.example.com' and kind = 'app'"));
        Assert.Equal(NewKey, (await h.Links.Centre.Kit.App.Services.GetRequiredService<AppConnections>().GetAsync("https://ai.example.com", CancellationToken.None))!.Key);
    }
}
