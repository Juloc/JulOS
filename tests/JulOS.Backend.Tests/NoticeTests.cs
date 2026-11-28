using System.Net;
using System.Security.Cryptography;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>Die Glocke (docs/SHELL-UMBAU.md Punkt 17): Meldungen des Servers mit gesehen und erledigt, nur die eigenen; Passkeys stehen in der Liste; die Push-Nachricht traegt die Nummer.</summary>
public sealed class NoticeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static async Task<Guid> UserAsync(TestDb db, string name) =>
        await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ($1, 'x', 'x', true) returning id", name);

    [Fact]
    public async Task The_store_lists_only_open_own_entries_and_marks_seen_and_done_per_user()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync();
        var store = new PushStore(db.Data, new SecretBox(null));
        Guid jul = await UserAsync(db, "jul"), other = await UserAsync(db, "ana"), host = Guid.NewGuid();
        var disk = await store.AddLogAsync(jul, T0, host, "nas", "disk", "alert", "/srv 93 %", "sent", ct);
        var key = await store.AddLogAsync(jul, T0.AddMinutes(1), null, "Pixel", "passkey_added", "alert", null, "none", ct);
        await store.AddLogAsync(jul, T0.AddMinutes(2), null, "JulOS", "test", "alert", null, "sent", ct);      // die Testmeldung steht nicht in der Glocke
        var foreign = await store.AddLogAsync(other, T0, host, "nas", "reboot", "alert", null, "sent", ct);

        var list = await store.NoticesAsync(jul, ct: ct);
        Assert.Equal([key, disk], list.Select(n => n.Id));
        Assert.All(list, n => Assert.False(n.Seen));

        Assert.Equal(1, await store.SeenAsync(jul, disk, T0, ct));                    // bis zu einer Nummer
        Assert.Equal(0, await store.SeenAsync(other, key, T0, ct));                   // fremde Eintraege bleiben unberuehrt
        Assert.Equal([false, true], (await store.NoticesAsync(jul, ct: ct)).Select(n => n.Seen));

        Assert.False(await store.DoneAsync(other, disk, T0, ct));                     // nicht der eigene: nicht gefunden
        Assert.True(await store.DoneAsync(jul, disk, T0, ct));
        Assert.Equal([key], (await store.NoticesAsync(jul, ct: ct)).Select(n => n.Id));
        Assert.Equal(4, (await store.LogAsync(jul, null, 50, ct)).Count + (await store.LogAsync(other, null, 50, ct)).Count);      // die Liste der Einstellungen behaelt alles

        await store.AddLogAsync(jul, T0.AddMinutes(3), host, "nas", "service", "alert", null, "sent", ct);
        Assert.Equal(1, await store.DoneAllAsync(jul, "security", T0, ct));          // nur die Passkeys
        Assert.Equal("service", Assert.Single(await store.NoticesAsync(jul, ct: ct)).Rule);
        Assert.Equal(1, await store.DoneAllAsync(jul, null, T0, ct));
        Assert.Empty(await store.NoticesAsync(jul, ct: ct));
        Assert.Single(await store.NoticesAsync(other, ct: ct));
        Assert.NotEqual(0, foreign);
    }

    [Fact]
    public async Task The_routes_need_a_session_change_only_own_entries_and_name_the_group()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db);
        var http = app.Http();
        var (cookie, user) = await SignedInAsync(http, db);
        var ct = TestContext.Current.CancellationToken;
        var store = new PushStore(db.Data, new SecretBox(null));
        var disk = await store.AddLogAsync(user, T0, Guid.NewGuid(), "nas", "disk", "alert", "/srv 93 %", "sent", ct);
        var key = await store.AddLogAsync(user, T0.AddMinutes(1), null, "Pixel", "passkey_removed", "alert", null, "none", ct);
        var foreign = await store.AddLogAsync(await UserAsync(db, "ana"), T0, null, "x", "reboot", "alert", null, "sent", ct);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/notices", ct)).StatusCode);
        var body = await Json(await http.SendAsync(Req(HttpMethod.Get, "/api/notices", cookie), ct));
        Assert.Equal(2, body.GetProperty("unseen").GetInt32());
        Assert.Equal(["security", "hosts"], body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("group").GetString()));

        // Aenderungen brauchen die Sonderkopfzeile (wie jede Aenderung)
        var bare = new HttpRequestMessage(HttpMethod.Post, $"/api/notices/{disk}/done"); bare.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(bare, ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Post, "/api/notices/seen", cookie, new { upTo = key }), ct)).StatusCode);
        Assert.Equal(0, (await Json(await http.SendAsync(Req(HttpMethod.Get, "/api/notices", cookie), ct))).GetProperty("unseen").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(Req(HttpMethod.Post, $"/api/notices/{foreign}/done", cookie), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.SendAsync(Req(HttpMethod.Post, $"/api/notices/{disk}/done", cookie), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(Req(HttpMethod.Post, "/api/notices/done-all", cookie, new { group = "alles" }), ct)).StatusCode);
        Assert.Equal(1, (await Json(await http.SendAsync(Req(HttpMethod.Post, "/api/notices/done-all", cookie, new { group = (string?)null }), ct))).GetProperty("changed").GetInt32());
        Assert.Empty((await Json(await http.SendAsync(Req(HttpMethod.Get, "/api/notices", cookie), ct))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_passkey_event_is_logged_and_the_push_payload_carries_the_log_number()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync();
        var user = await UserAsync(db, "jul");
        var time = new ManualTime(T0);
        var store = new PushStore(db.Data, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        var push = new PushService(store, new HttpClient(new NoCalls()), new HitCounter(time), time, NullLogger<PushService>.Instance);

        var outcome = await push.LogAndSendAsync(user, "Pixel", "passkey_added", ct);
        Assert.Equal(0, outcome.Devices);
        var row = Assert.Single(await store.LogAsync(user, null, 10, ct));
        Assert.Equal(("Pixel", "passkey_added", "none"), (row.HostName, row.Rule, row.Push));     // ohne Geraet: nur in der Liste
        Assert.Equal(row.Id, Assert.Single(await store.NoticesAsync(user, ct: ct)).Id);

        var json = System.Text.Encoding.UTF8.GetString(PushPayload.Build([new PushItem("nas", "disk", "alert", null, 41)]));
        Assert.Contains("\"l\":41", json);
        Assert.DoesNotContain("\"l\"", System.Text.Encoding.UTF8.GetString(PushPayload.Build([new PushItem("JulOS", "test", "alert", null)])));
    }

    private sealed class NoCalls : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new InvalidOperationException("kein Geraet, kein Aufruf");
    }
}
