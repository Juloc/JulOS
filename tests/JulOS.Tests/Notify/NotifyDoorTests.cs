using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Notify;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Notify;

/// <summary>
/// The door of the messages of apps (step 5b, decision 65: <c>POST /api/apps/notify</c>) on the imported made-up install: the key of an app with the right <c>notify</c>, the audience only people with a role in THAT app, the body cap, the limits, a key that was delivered, and the
/// notice of an AI approval. Every key and every person here is a throwaway (SEC-06).
/// </summary>
public class NotifyDoorTests
{
    private sealed class Notices : IAsyncDisposable
    {
        public ToolsHost Host = null!;
        public readonly string Key = ConnectRules.NewKey(), KeyNoScope = ConnectRules.NewKey(), KeyUnlinked = ConnectRules.NewKey();
        public readonly Guid LinkedApp = Guid.NewGuid();

        public static async Task<Notices> StartAsync(Action<IServiceCollection>? more = null)
        {
            var n = new Notices { Host = await ToolsHost.OverAsync(await IssuerHost.StartAsync(more: more), OldInstall.AppId, ToolsHost.AppOrigin, ToolsHost.ToolApp, connectAi: false, link: false) };          // the test links its own apps below
            await n.Connect(n.LinkedApp, "https://app.example.com", n.Key, "notify");
            await n.Host.Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, 'todo', 'https://app.example.com')", n.LinkedApp, OldInstall.AppId);
            await n.Connect(Guid.NewGuid(), "https://other.example.com", n.KeyNoScope, "vault");
            await n.Connect(Guid.NewGuid(), "https://third.example.com", n.KeyUnlinked, "notify");
            return n;
        }

        private Task Connect(Guid id, string origin, string key, string scope) => Host.Data.ExecAsync(
            "insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'Todo', $3, $4, $5, now(), 'app', $6)", id, origin, origin + "/connect/back", new[] { scope }, ConnectRules.Hash(key), OldInstall.IssuerAddress);

        public sealed record Answer(HttpStatusCode Status, JsonElement Body)
        {
            public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
            public string[] Delivered => Body.TryGetProperty("results", out var r) ? [.. r.EnumerateArray().Select(x => x.GetProperty("delivered").GetString()!)] : [];
            public string? Dropped => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("dropped", out var d) ? d.GetString() : null;
        }

        public async Task<Answer> SendAsync(string body, string? key = null, bool noKey = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, NotifyPaths.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (!noKey) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? Key));
            using var response = await Host.Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            JsonElement json = default;
            if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
            return new Answer(response.StatusCode, json);
        }

        public static string Message(object audience, string title = "New list", string? dedupe = null, string href = "/lists/1") =>
            JsonSerializer.Serialize(new { kind = "list", title, body = "Somebody shared a list.", href, audience, dedupe });

        public static object ToPerson(Guid sub) => new { person = sub.ToString() };

        public Task<long> CountAsync(Guid user) => Host.Data.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and kind = 'app.notice'", user);

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed class Sent : Base.Web.Notifications.INotificationSink
    {
        public readonly List<string?> Icons = [];
        public ValueTask SentAsync(Base.Web.Notifications.NotificationSent sent, CancellationToken ct) { Icons.Add(sent.IconApp); return ValueTask.CompletedTask; }
    }

    // base decision 1089: the phone shows the icon of the app the message is about, named by the id the desk knows, not by the connected app's
    [Fact]
    public async Task A_message_of_a_connected_app_names_that_apps_id_for_the_icon()
    {
        var sink = new Sent();
        await using var n = await Notices.StartAsync(s => s.AddSingleton<Base.Web.Notifications.INotificationSink>(sink));
        Assert.Equal(["hub"], (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub)))).Delivered);
        Assert.Equal([OldInstall.AppId.ToString("D")], sink.Icons);
    }

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps()
    {
        await using var n = await Notices.StartAsync();
        var mapped = n.Host.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/apps/notify"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).ToList();
        Assert.Equal(NotifyPaths.RawDoors.Select(d => (d.Method, d.Path)).ToList(), mapped);
    }

    [Fact]
    public async Task Without_a_key_with_a_wrong_one_or_with_a_key_that_lacks_the_right_the_door_is_closed()
    {
        await using var n = await Notices.StartAsync();
        var body = Notices.Message(Notices.ToPerson(OldInstall.MemberSub));
        Assert.Equal(HttpStatusCode.Unauthorized, (await n.SendAsync(body, noKey: true)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await n.SendAsync(body, key: "wrong")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await n.SendAsync(body, key: n.KeyNoScope)).Status);
        Assert.Equal(0, await n.CountAsync(OldInstall.MemberId));
    }

    [Fact]
    public async Task A_message_reaches_a_person_with_a_role_in_that_app_and_the_owner_with_the_name_of_the_app_in_front_and_never_a_person_without_one()
    {
        await using var n = await Notices.StartAsync();
        var sent = await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub)));
        Assert.Equal(HttpStatusCode.OK, sent.Status);
        Assert.Equal(["hub"], sent.Delivered);
        Assert.Equal("Todo: New list", await n.Host.Data.ScalarAsync<string>("select title from notifications where user_id = $1 and kind = 'app.notice'", OldInstall.MemberId));
        Assert.Equal("Todo", await n.Host.Data.ScalarAsync<string>("select from_name from notifications where user_id = $1 and kind = 'app.notice'", OldInstall.MemberId));
        Assert.Equal("https://app.example.com/lists/1", await n.Host.Data.ScalarAsync<string>("select link from notifications where user_id = $1 and kind = 'app.notice'", OldInstall.MemberId));

        // the guest holds no role in THIS app (only one in another): nobody is reached and the answer says no more than for an unknown person
        foreach (var sub in new[] { OldInstall.GuestSub, Guid.NewGuid() })
        {
            var refused = await n.SendAsync(Notices.Message(Notices.ToPerson(sub)));
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Empty(refused.Delivered);
            Assert.Equal("no_recipient", refused.Dropped);
        }
        Assert.Equal(0, await n.CountAsync(OldInstall.GuestId));
        Assert.Equal(1, await n.CountAsync(OldInstall.MemberId));

        // the owner of the centre holds admin in every app without a row of oidc_roles (the centre gives the owner none): reached all the same
        Assert.Equal(0L, await n.Host.Data.ScalarAsync<long>("select count(*) from oidc_roles where user_id = $1", OldInstall.OwnerId));
        Assert.Equal(["hub"], (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.OwnerSub), title: "For the owner"))).Delivered);
        Assert.Equal(1, await n.CountAsync(OldInstall.OwnerId));
    }

    [Fact]
    public async Task A_role_reaches_everybody_who_holds_it_in_that_app_and_admin_reaches_the_owner()
    {
        await using var n = await Notices.StartAsync();
        var sent = await n.SendAsync(Notices.Message(new { role = "editor" }));
        Assert.Equal(["hub"], sent.Delivered);                                   // the member holds "editor" in this app
        Assert.Equal(1, await n.CountAsync(OldInstall.MemberId));
        // "user" is held by the guest in ANOTHER app and by a person who is not active here: nobody in this app
        var none = await n.SendAsync(Notices.Message(new { role = "user" }));
        Assert.Empty(none.Delivered);
        Assert.Equal(0, await n.CountAsync(OldInstall.GuestId));
        Assert.Equal(0, await n.CountAsync(OldInstall.PendingId));
        // "admin" is the owner's role in a base app, without a row: the owner is reached, and nobody else is
        var admins = await n.SendAsync(Notices.Message(new { role = "admin" }, title: "To the admins"));
        Assert.Equal(["hub"], admins.Delivered);
        Assert.Equal(OldInstall.OwnerSub.ToString(), Assert.Single(admins.Body.GetProperty("results").EnumerateArray()).GetProperty("person").GetString());
        Assert.Equal(1, await n.CountAsync(OldInstall.OwnerId));
    }

    [Fact]
    public async Task A_role_answers_a_person_without_a_sub_without_a_person_and_never_with_the_internal_id()
    {
        await using var n = await Notices.StartAsync();
        var first = await n.SendAsync(Notices.Message(new { role = "editor" }));
        Assert.Equal(OldInstall.MemberSub.ToString(), first.Body.GetProperty("results")[0].GetProperty("person").GetString());
        await n.Host.Data.ExecAsync("delete from person_sub where user_id = $1", OldInstall.MemberId);          // not signed in through the centre yet
        var sent = await n.SendAsync(Notices.Message(new { role = "editor" }, title: "Again"));
        Assert.Equal(["hub"], sent.Delivered);
        var result = sent.Body.GetProperty("results")[0];
        Assert.False(result.TryGetProperty("person", out _), sent.Body.GetRawText());
        Assert.DoesNotContain(OldInstall.MemberId.ToString(), sent.Body.GetRawText());
    }

    [Fact]
    public async Task An_app_that_is_not_linked_a_body_that_is_too_big_and_a_wrong_message_are_refused()
    {
        await using var n = await Notices.StartAsync();
        var body = Notices.Message(Notices.ToPerson(OldInstall.MemberSub));
        var unlinked = await n.SendAsync(body, key: n.KeyUnlinked);
        Assert.Equal(HttpStatusCode.Forbidden, unlinked.Status);
        Assert.Equal("app_disabled", unlinked.Code);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub), title: "x") .Replace("Somebody", new string('a', 9000)))).Status);

        Assert.Equal("bad_title", (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub), title: new string('t', 61)))).Code);
        Assert.Equal("bad_href", (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub), href: "https://evil.example.com/"))).Code);
        Assert.Equal("bad_audience", (await n.SendAsync(Notices.Message(new { person = "not-a-sub" }))).Code);
        Assert.Equal("bad_audience", (await n.SendAsync(Notices.Message(new { person = OldInstall.MemberSub.ToString(), role = "user" }))).Code);
        Assert.Equal("bad_request", (await n.SendAsync("[1]")).Code);
        Assert.Equal(0, await n.CountAsync(OldInstall.MemberId));
    }

    [Fact]
    public async Task The_same_key_is_delivered_once_inside_the_window_and_the_history_holds_no_text()
    {
        await using var n = await Notices.StartAsync();
        var body = Notices.Message(Notices.ToPerson(OldInstall.MemberSub), title: "A secret title", dedupe: "list-1");
        Assert.Equal(["hub"], (await n.SendAsync(body)).Delivered);
        var again = await n.SendAsync(body);
        Assert.Equal("duplicate", again.Dropped);
        Assert.Equal(1, await n.CountAsync(OldInstall.MemberId));
        var lines = await n.Host.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'app.notify'");
        Assert.Equal(2, lines);
        Assert.Equal(0, await n.Host.Data.ScalarAsync<long>("select count(*) from account_audit where detail like '%secret%' or detail like '%list-1%' or detail like '%lists/1%'"));
    }

    [Fact]
    public async Task The_dedupe_key_is_made_from_the_whole_person_in_one_written_form()
    {
        await using var n = await Notices.StartAsync();
        var sub = OldInstall.MemberSub.ToString("D");
        Assert.Equal(["hub"], (await n.SendAsync(Notices.Message(new { person = sub }, dedupe: "list-5"))).Delivered);
        // the same person written in upper case or with braces is the same key: dropped
        Assert.Equal("duplicate", (await n.SendAsync(Notices.Message(new { person = sub.ToUpperInvariant() }, dedupe: "list-5"))).Dropped);
        Assert.Equal("duplicate", (await n.SendAsync(Notices.Message(new { person = "{" + sub + "}" }, dedupe: "list-5"))).Dropped);
        Assert.Equal(1, await n.CountAsync(OldInstall.MemberId));
        // the history line holds the short form of the one written form
        Assert.Equal(3, await n.Host.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'app.notify' and detail like '% person=' || $1::text", sub[..8]));
    }

    [Fact]
    public async Task A_person_gets_five_messages_an_hour_from_one_app_and_the_sixth_is_at_the_limit()
    {
        await using var n = await Notices.StartAsync();
        for (var i = 0; i < 5; i++) Assert.Equal(["hub"], (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub), title: "n" + i))).Delivered);
        Assert.Equal(["limit"], (await n.SendAsync(Notices.Message(Notices.ToPerson(OldInstall.MemberSub), title: "n6"))).Delivered);
        Assert.Equal(5, await n.CountAsync(OldInstall.MemberId));
    }

    [Fact]
    public async Task A_request_for_approval_is_told_to_the_person_once_with_the_request_as_its_key_and_the_link_to_it()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var first = await h.ProposeAsync("save_item", "{\"title\":\"x\"}");
        var id = ToolsHost.ProposalOf(first);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and kind = 'approval'", OldInstall.MemberId));
        Assert.Equal(id.ToString("D"), await h.Data.ScalarAsync<string>("select key from notifications where user_id = $1 and kind = 'approval'", OldInstall.MemberId));
        Assert.Equal("/approvals/" + id.ToString("D"), await h.Data.ScalarAsync<string>("select link from notifications where user_id = $1 and kind = 'approval'", OldInstall.MemberId));

        // the agent asks again for the same values: the same request, no second notice
        Assert.Equal(id, ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"x\"}")));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and kind = 'approval'", OldInstall.MemberId));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from notifications where user_id <> $1 and kind = 'approval'", OldInstall.MemberId));
    }
}
