using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using JulOS.Google;
using JulOS.Links;
using JulOS.Tests.Import;
using JulOS.Tests.Links;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Google;

/// <summary>
/// The Google client of JulOS (decision 144): the door <c>GET /api/apps/v1/google-client</c> (the key of a live link with the strong right <c>google</c>: 401, 403, 404 not_set, 200, the limit of 30 an hour, one history line per answered call with no secret in it),
/// the owner's page <c>/settings/google</c> (the secret is never in a page, the list of the apps with the right and their return addresses) and the pure rules. Every key, app, id and secret here is made up (SEC-06).
/// </summary>
public partial class GoogleClientTests
{
    private const string Secret = "GOCSPX-throwaway-secret-0123456789", ClientId = "123456789-throwaway.apps.example.com";
    private const string Todo = "https://todo.example.com", Notes = "https://notes.example.com";

    private sealed class World : IAsyncDisposable
    {
        public LinksHost Host = null!;
        public readonly string Key = ConnectRules.NewKey(), KeyOther = ConnectRules.NewKey(), KeyNoRight = ConnectRules.NewKey(), KeyRevoked = ConnectRules.NewKey();

        public static async Task<World> StartAsync()
        {
            var w = new World { Host = await LinksHost.StartAsync() };
            await w.ConnectAsync(Todo, w.Key, "Todo", "google,report");
            await w.ConnectAsync(Notes, w.KeyOther, "Notes", "google");
            await w.ConnectAsync("https://third.example.com", w.KeyNoRight, "Third", "report,notify,tools");          // a live link, but without the right
            var revoked = await w.ConnectAsync("https://fourth.example.com", w.KeyRevoked, "Fourth", "google");
            await w.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", CancellationToken.None, revoked);
            return w;
        }

        private async Task<Guid> ConnectAsync(string origin, string key, string name, string scopes)
        {
            var id = Guid.NewGuid();
            await Host.Centre.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, $3, $4, $5, $6, now(), 'app', $7)",
                CancellationToken.None, id, origin, name, origin + "/connect/back", scopes.Split(','), ConnectRules.Hash(key), OldInstall.IssuerAddress);
            return id;
        }

        public sealed record Answer(HttpStatusCode Status, JsonElement Body, string Raw, string? CacheControl, string? RetryAfter)
        {
            public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
        }

        public async Task<Answer> FetchAsync(string? key, bool noKey = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GooglePaths.Path);
            if (!noKey) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? Key));
            using var response = await Host.Centre.Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            JsonElement json = default;
            if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
            return new Answer(response.StatusCode, json, raw, response.Headers.CacheControl?.ToString(), response.Headers.TryGetValues("Retry-After", out var ra) ? ra.First() : null);
        }

        /// <summary>The owner saves the client as the page's own form posts it (with the press of "Really?").</summary>
        public Task<LinksHost.R> SaveAsync(params (string, string)[] fields) => Host.PostAsync(GooglePage.Address, Host.Owner, OldInstall.OwnerId, fields);

        public Task<LinksHost.R> SaveFileAsync(string json) => SaveAsync(("client_json", json));

        public Task<long> HistoryAsync(string evt) => Host.CountAsync("select count(*) from account_audit where event = $1", evt);

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static string File(string clientId = ClientId, string secret = Secret, params string[] uris) =>
        JsonSerializer.Serialize(new { web = new { client_id = clientId, project_id = "throwaway", auth_uri = "https://accounts.google.com/o/oauth2/auth", token_uri = "https://oauth2.googleapis.com/token", client_secret = secret, redirect_uris = uris } });

    private static string Callback(string origin) => origin + "/outside/google/callback";

    // ---- the door ----

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps()
    {
        await using var w = await World.StartAsync();
        var mapped = w.Host.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/apps/v1/google-client"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).ToList();
        Assert.Equal(GooglePaths.RawDoors.Select(d => (d.Method, d.Path)).ToList(), mapped);
    }

    [Fact]
    public async Task No_key_a_wrong_one_or_a_revoked_one_is_401_and_a_live_key_without_the_right_is_403_and_nothing_is_written()
    {
        await using var w = await World.StartAsync();
        await w.SaveFileAsync(File());
        foreach (var answer in new[] { await w.FetchAsync(null, noKey: true), await w.FetchAsync("wrong"), await w.FetchAsync("cak_not-a-key-of-anybody"), await w.FetchAsync(w.KeyRevoked) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
            Assert.Equal("unauthorized", answer.Code);
            Assert.DoesNotContain(Secret, answer.Raw);
        }
        var noRight = await w.FetchAsync(w.KeyNoRight);
        Assert.Equal(HttpStatusCode.Forbidden, noRight.Status);
        Assert.Equal("forbidden", noRight.Code);
        Assert.Equal("no-store", noRight.CacheControl);
        Assert.DoesNotContain(Secret, noRight.Raw);
        Assert.Equal(0, await w.HistoryAsync(ReadGoogleForApp.Event));
    }

    [Fact]
    public async Task With_the_right_and_no_client_the_answer_is_404_not_set_and_one_history_line_says_so()
    {
        await using var w = await World.StartAsync();
        var answer = await w.FetchAsync(w.Key);
        Assert.Equal(HttpStatusCode.NotFound, answer.Status);
        Assert.Equal("not_set", answer.Code);
        Assert.Equal("no-store", answer.CacheControl);
        Assert.Equal(1, await w.HistoryAsync(ReadGoogleForApp.Event));
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from account_audit where event = 'google.client' and user_name = 'Todo' and detail like 'app=https://todo.example.com version=none%'"));
    }

    [Fact]
    public async Task With_a_client_the_answer_is_200_with_the_three_fields_and_no_store_and_the_history_has_the_app_and_the_version_but_never_the_secret()
    {
        await using var w = await World.StartAsync();
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveFileAsync(File())).Status);
        var answer = await w.FetchAsync(w.Key);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal("no-store", answer.CacheControl);
        Assert.Equal(["clientId", "clientSecret", "version"], answer.Body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(ClientId, answer.Body.GetProperty("clientId").GetString());
        Assert.Equal(Secret, answer.Body.GetProperty("clientSecret").GetString());
        Assert.Equal(1, answer.Body.GetProperty("version").GetInt32());
        // a second app with the right gets the same client
        Assert.Equal(Secret, (await w.FetchAsync(w.KeyOther)).Body.GetProperty("clientSecret").GetString());

        Assert.Equal(2, await w.HistoryAsync(ReadGoogleForApp.Event));
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from account_audit where event = 'google.client' and user_name = 'Todo' and detail = 'app=https://todo.example.com version=1'"));
        // no line of the whole history, and no line of any other table that holds text of a call, has the secret
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from account_audit a where a::text like '%' || $1 || '%'", Secret));
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from connected_apps a where a::text like '%' || $1 || '%'", Secret));
    }

    [Fact]
    public async Task The_31st_call_in_an_hour_is_429_for_that_link_alone_and_counts_no_history_line_and_the_hour_renews_it()
    {
        await using var w = await World.StartAsync();
        await w.SaveFileAsync(File());
        for (var i = 0; i < GooglePaths.CallsPerHour; i++) Assert.Equal(HttpStatusCode.OK, (await w.FetchAsync(w.Key)).Status);
        var over = await w.FetchAsync(w.Key);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.Status);
        Assert.Equal("rate_limited", over.Code);
        Assert.Equal("60", over.RetryAfter);
        Assert.DoesNotContain(Secret, over.Raw);
        Assert.Equal(GooglePaths.CallsPerHour, await w.Host.CountAsync("select count(*) from account_audit where event = 'google.client' and user_name = 'Todo'"));
        Assert.Equal(HttpStatusCode.OK, (await w.FetchAsync(w.KeyOther)).Status);          // another link has its own count
        w.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.OK, (await w.FetchAsync(w.Key)).Status);
    }

    // ---- the page of the owner ----

    [Fact]
    public async Task Only_the_owner_gets_in_and_a_member_can_neither_read_nor_save_nor_remove()
    {
        await using var w = await World.StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Host.GetAsync(GooglePage.Address, w.Host.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Host.PostAsync(GooglePage.Address, w.Host.Member, OldInstall.MemberId, ("client_json", File()))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Host.PostAsync(GooglePage.Address, w.Host.Member, OldInstall.MemberId, ("do", "remove"))).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await w.Host.GetAsync(GooglePage.Address, null)).Status);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_client"));
        Assert.Equal(HttpStatusCode.OK, (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Status);
    }

    [Fact]
    public async Task The_secret_is_sealed_in_the_table_and_never_in_any_page_not_after_saving_and_not_after_a_wrong_post()
    {
        await using var w = await World.StartAsync();
        var saved = await w.SaveFileAsync(File(uris: [Callback(Todo)]));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal(GooglePage.Address, saved.Location);
        Assert.DoesNotContain(Secret, saved.Html);
        Assert.Equal(1, await w.HistoryAsync(SaveGoogleClient.Event));
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from account_audit a where a::text like '%' || $1 || '%'", Secret));

        // the table holds the id and a sealed secret; the plain secret is not in the bytes
        Assert.Equal(ClientId, await w.Host.ScalarAsync<string>("select client_id from google_client"));
        Assert.False(await w.Host.ScalarAsync<bool>("select position(convert_to($1, 'UTF8') in secret_sealed) > 0 from google_client", Secret));
        var box = w.Host.Centre.Kit.App.Services.GetRequiredService<SecretBox>();
        var (id, sealedSecret) = (await w.Host.Centre.Data.QueryAsync("select id, secret_sealed from google_client", r => (r.GetGuid(0), (byte[])r[1]), CancellationToken.None)).Single();
        Assert.Equal(Secret, box.Decrypt(sealedSecret, id));

        // the pages: the settings, the centre and the diagnose page never carry it, and the settings page says that a secret is stored
        var page = await w.Host.GetAsync(GooglePage.Address, w.Host.Owner);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains(ClientId, page.Html);
        Assert.Contains("Stored, never shown again", page.Html);
        foreach (var path in new[] { GooglePage.Address, "/settings", "/centre", "/settings/diagnose", "/store" })
        {
            var html = (await w.Host.GetAsync(path, w.Host.Owner)).Html;
            Assert.DoesNotContain(Secret, html);
            Assert.DoesNotContain("throwaway-secret", html);
        }

        // a wrong post (the file together with a typed id) shows the page again with the error and does not write the secret back, in the file field or anywhere
        var wrong = await w.SaveAsync(("client_json", File()), ("client_id", "typed"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("not both", wrong.Html);
        Assert.DoesNotContain(Secret, wrong.Html);
        var typedWrong = await w.SaveAsync(("client_id", "has space"), ("client_secret", Secret));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, typedWrong.Status);
        Assert.DoesNotContain(Secret, typedWrong.Html);
    }

    [Fact]
    public async Task Typed_values_work_an_empty_secret_keeps_the_stored_one_for_the_same_id_alone_and_the_version_grows_only_when_the_id_or_the_secret_changes()
    {
        await using var w = await World.StartAsync();
        // a first save needs the secret
        var first = await w.SaveAsync(("client_id", ClientId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, first.Status);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_client"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveAsync(("client_id", ClientId), ("client_secret", Secret), ("redirect_uris", Callback(Todo) + "\n\n" + Callback(Todo) + "\n" + Callback(Notes)))).Status);
        Assert.Equal(2, (await w.Host.ScalarAsync<string[]>("select redirect_uris from google_client")).Length);          // the double is one
        Assert.Equal(1, await w.Host.ScalarAsync<int>("select version from google_client"));

        // the addresses alone, the secret left empty: the version stays and the secret is the old one
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveAsync(("client_id", ClientId), ("client_secret", ""), ("redirect_uris", Callback(Todo)))).Status);
        Assert.Equal(1, await w.Host.ScalarAsync<int>("select version from google_client"));
        Assert.Equal(Secret, (await w.FetchAsync(w.Key)).Body.GetProperty("clientSecret").GetString());

        // a new secret and a new id are a new version
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveAsync(("client_id", ClientId), ("client_secret", Secret + "-2"), ("redirect_uris", Callback(Todo)))).Status);
        Assert.Equal(2, await w.Host.ScalarAsync<int>("select version from google_client"));
        // a new id with the secret left empty is refused: the old secret belongs to the old client
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.SaveAsync(("client_id", "another." + ClientId), ("client_secret", ""), ("redirect_uris", ""))).Status);
        Assert.Equal(2, await w.Host.ScalarAsync<int>("select version from google_client"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveAsync(("client_id", "another." + ClientId), ("client_secret", Secret + "-2"), ("redirect_uris", ""))).Status);
        var answer = await w.FetchAsync(w.Key);
        Assert.Equal((3, "another." + ClientId, Secret + "-2"), (answer.Body.GetProperty("version").GetInt32(), answer.Body.GetProperty("clientId").GetString(), answer.Body.GetProperty("clientSecret").GetString()));
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from google_client"));
    }

    [Fact]
    public async Task Removing_the_client_makes_the_door_answer_not_set_again_and_a_history_line()
    {
        await using var w = await World.StartAsync();
        await w.SaveFileAsync(File());
        Assert.Equal(HttpStatusCode.OK, (await w.FetchAsync(w.Key)).Status);
        var gone = await w.Host.PostAsync(GooglePage.Address, w.Host.Owner, OldInstall.OwnerId, ("do", "remove"));
        Assert.Equal(HttpStatusCode.SeeOther, gone.Status);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_client"));
        Assert.Equal("not_set", (await w.FetchAsync(w.Key)).Code);
        Assert.Equal(1, await w.HistoryAsync(RemoveGoogleClient.Event));
        Assert.Contains("No Google client is set yet", (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Html);
    }

    [Fact]
    public async Task The_page_shows_the_one_address_of_JulOS_to_copy_whether_the_client_lists_it_and_the_apps_that_use_it()
    {
        await using var w = await World.StartAsync();
        var hub = OldInstall.IssuerAddress + "/outside/google/callback";
        var empty = (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Html.Replace("<wbr>", "");
        Assert.Contains(hub, empty);
        // no address per app any more, and no badge while no client is stored
        Assert.DoesNotContain(Callback(Todo), empty);
        Assert.DoesNotContain(Callback(Notes), empty);
        Assert.DoesNotContain("Listed at Google", empty);
        Assert.DoesNotContain("Add it at Google", empty);
        Assert.Contains(Todo, empty);
        Assert.Contains(Notes, empty);
        Assert.DoesNotContain("third.example.com", empty);          // no right
        Assert.DoesNotContain("fourth.example.com", empty);          // revoked

        await w.SaveFileAsync(File(uris: [hub, "https://elsewhere.example.com/other"]));
        var listed = (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Html.Replace("<wbr>", "");
        Assert.Contains("Listed at Google", listed);
        Assert.DoesNotContain("Add it at Google", listed);

        // the exact address counts: a trailing slash is not it
        await w.SaveAsync(("client_id", ClientId), ("client_secret", ""), ("redirect_uris", hub + "/"));
        var other = (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Html.Replace("<wbr>", "");
        Assert.Contains("Add it at Google", other);
        Assert.DoesNotContain("Listed at Google", other);

        // with no public address JulOS says so and guesses none (the client listed nothing, so no text of the form holds an address either)
        await w.SaveAsync(("client_id", ClientId), ("client_secret", ""), ("redirect_uris", ""));
        await w.Host.Centre.Data.ExecAsync("delete from instance_settings where key = 'oidc.issuer'", CancellationToken.None);
        var none = (await w.Host.GetAsync(GooglePage.Address, w.Host.Owner)).Html.Replace("<wbr>", "");
        Assert.Contains("JulOS has no public address yet", none);
        Assert.DoesNotContain("/outside/google/callback", none);
    }

    [Fact]
    public async Task A_file_that_is_not_the_client_of_a_web_application_is_refused_as_a_whole()
    {
        await using var w = await World.StartAsync();
        foreach (var bad in new[]
        {
            "not json", "{}", "[]", File().Replace("\"web\"", "\"installed\""), File(uris: ["http://todo.example.com/outside/google/callback"]), File(uris: ["https://a.example.com/x#frag"]),
            "{\"web\":{\"client_id\":\"a\"},\"installed\":{}}", "{\"web\":{\"client_id\":\"has space\",\"client_secret\":\"s\"}}", "{\"web\":{\"client_id\":\"a\",\"client_secret\":3}}",
        })
        {
            var answer = await w.SaveFileAsync(bad);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);
            Assert.Contains("not the client file of a Google web client", answer.Html);
        }
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_client"));
    }

    // ---- the pure rules ----

    [Fact]
    public void The_rules_read_the_client_file_the_addresses_and_the_callback()
    {
        var file = GoogleRules.File(File(uris: [Callback(Todo), Callback(Todo), "http://localhost:5000/outside/google/callback"]));
        Assert.NotNull(file);
        Assert.Equal((ClientId, Secret), (file!.Value.ClientId, file.Value.Secret));
        Assert.Equal([Callback(Todo), "http://localhost:5000/outside/google/callback"], file.Value.Uris);
        Assert.Empty(GoogleRules.File("{\"web\":{\"client_id\":\"a\",\"client_secret\":\"b\"}}")!.Value.Uris);
        Assert.Null(GoogleRules.File(new string('x', GoogleRules.MaxJson + 1)));

        Assert.True(GoogleRules.UriOk("https://a.example.com/outside/google/callback"));
        Assert.True(GoogleRules.UriOk("http://127.0.0.1:5000/cb"));
        foreach (var bad in new[] { "http://a.example.com/cb", "ftp://a.example.com", "https://u:p@a.example.com/cb", "https://a.example.com/cb#x", "a.example.com/cb", "https://a.example.com/c b", "", "javascript:alert(1)" }) Assert.False(GoogleRules.UriOk(bad), bad);
        Assert.Equal([Callback(Todo)], GoogleRules.Lines("  " + Callback(Todo) + "  \r\n\n" + Callback(Todo)));
        Assert.Null(GoogleRules.Lines("https://a.example.com/x\nnot an address"));
        Assert.Null(GoogleRules.Lines(string.Join('\n', Enumerable.Range(0, GoogleRules.MaxUris + 1).Select(i => $"https://a{i}.example.com/cb"))));

        Assert.Equal(Callback(Todo), GooglePaths.Callback(Todo));
        Assert.Equal(Callback(Todo), GooglePaths.Callback(Todo + "/"));
        Assert.True(GoogleRules.Listed([Callback(Todo)], Callback(Todo)));
        Assert.False(GoogleRules.Listed([Callback(Todo)], Callback(Notes)));
        // the secret is in no text of the records
        Assert.DoesNotContain(Secret, new GoogleClientDone(ClientId, Secret, 1).ToString());
        Assert.DoesNotContain(Secret, new GoogleSaveInput("", ClientId, Secret, "").ToString());
    }

    [Fact]
    public void The_right_is_offered_strong_owner_only_with_its_texts_in_both_languages()
    {
        Assert.Contains(LinkRules.Scopes, s => s.Key == "google" && s.TextKey == "connect.scope.google");
        Assert.Contains("google", LinkRules.Offered);
        Assert.True(LinkRules.IsOwnerOnly("google"));
        Assert.True(JulOS.Store.StoreRules.IsStrong("google"));
        foreach (var lang in new[] { "en", "de" })
        {
            var texts = System.IO.File.ReadAllText(Path.Combine(SourceTexts(), lang + ".txt"));
            foreach (var key in new[] { "connect.scope.google", "link.scope.google", "store.right.google", "settings.google", "settings.sub.google", "google.title", "history.google.client", "history.google.saved", "history.google.removed" })
                Assert.Matches("(?m)^" + Regex.Escape(key) + " = .+$", texts);
        }
    }

    private static string SourceTexts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "JulOS", "Texts");
    }
}
