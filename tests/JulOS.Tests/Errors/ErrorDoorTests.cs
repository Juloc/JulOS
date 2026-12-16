using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Errors;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Errors;

/// <summary>
/// The error door (decision 133: <c>POST /api/apps/errors</c>) on the imported made-up install: the key of a live link with the right <c>report</c>, the body cap, the strict check of every report (a wrong one is dropped alone), the grouped upsert, the limit of calls,
/// the cap of groups per app, the daily sweep, and the owner-only services that read and clear. Every key, app and report here is made up (SEC-06).
/// </summary>
public class ErrorDoorTests
{
    private sealed class Reports : IAsyncDisposable
    {
        public ToolsHost Host = null!;
        public readonly string Key = ConnectRules.NewKey(), KeyOther = ConnectRules.NewKey(), KeyNoRight = ConnectRules.NewKey(), KeyRevoked = ConnectRules.NewKey();
        public Guid App, Other;

        public ManualTime Clock => Host.Clock;
        public DateTimeOffset Now => Clock.GetUtcNow();

        public static async Task<Reports> StartAsync()
        {
            var r = new Reports { Host = await ToolsHost.StartAsync(connectAi: false, link: false) };
            r.App = await r.ConnectAsync("https://app.example.com", r.Key, "report");
            r.Other = await r.ConnectAsync("https://other.example.com", r.KeyOther, "report,notify");
            await r.ConnectAsync("https://third.example.com", r.KeyNoRight, "notify,tools");          // an older link: valid, but without report
            var revoked = await r.ConnectAsync("https://fourth.example.com", r.KeyRevoked, "report");
            await r.Host.Data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", revoked);
            return r;
        }

        private async Task<Guid> ConnectAsync(string origin, string key, string scopes)
        {
            var id = Guid.NewGuid();
            await Host.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'Todo', $3, $4, $5, now(), 'app', $6)",
                id, origin, origin + "/connect/back", scopes.Split(','), ConnectRules.Hash(key), OldInstall.IssuerAddress);
            return id;
        }

        public sealed record Answer(HttpStatusCode Status, JsonElement Body, string? RetryAfter)
        {
            public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
            public int Taken => Body.GetProperty("taken").GetInt32();
            public int Dropped => Body.GetProperty("dropped").GetInt32();
        }

        public async Task<Answer> SendAsync(string body, string? key = null, bool noKey = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ErrorPaths.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (!noKey) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? Key));
            using var response = await Host.Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            JsonElement json = default;
            if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
            return new Answer(response.StatusCode, json, response.Headers.TryGetValues("Retry-After", out var ra) ? ra.First() : null);
        }

        public Task<Answer> SendAsync(IEnumerable<Dictionary<string, object?>> reports, string? key = null) => SendAsync(JsonSerializer.Serialize(new { reports }), key);

        /// <summary>A good report; <paramref name="with"/> replaces or adds fields, a value of <see cref="Gone"/> takes the field out.</summary>
        public Dictionary<string, object?> Report(params (string, object?)[] with)
        {
            var r = new Dictionary<string, object?>
            {
                ["kind"] = "exception", ["type"] = "System.InvalidOperationException", ["fingerprint"] = "0123456789abcdef", ["frames"] = new[] { "Todo.Items.Load:12", "Todo.Pages.ItemsPage.Define:40", "System.Linq.Enumerable+Iterator`1.MoveNext:7" },
                ["path"] = "/items", ["status"] = null, ["source"] = "ItemsPage", ["appVersion"] = "1.2.3", ["baseVersion"] = "2.0.1-dev.45",
                ["firstTime"] = Now.ToString("O"), ["time"] = Now.ToString("O"), ["count"] = 1,
            };
            foreach (var (name, value) in with) { if (ReferenceEquals(value, Gone)) r.Remove(name); else r[name] = value; }
            return r;
        }

        public static readonly object Gone = new();

        public Task<long> CountAsync(string sql = "select count(*) from app_errors", params object?[] args) => Host.Data.ScalarAsync<long>(sql, args);

        // ---- the services of the owner, as a person's session calls them ----

        public async Task<Result<TOut>> AsAsync<TIn, TOut>(Guid user, Func<IServiceProvider, Service<TIn, TOut>> service, TIn input)
        {
            var session = await Host.Centre.SessionOfAsync(user);
            await using var scope = Host.Centre.Kit.App.Services.CreateAsyncScope();
            var requests = scope.ServiceProvider.GetRequiredService<RequestScope>();
            await requests.ResolveCallerAsync(session, CancellationToken.None);
            return await requests.Run(service(scope.ServiceProvider), input, CancellationToken.None);
        }

        public Task<Result<AppErrorsView>> ReadAsync(Guid user, Guid app, int page = 1) => AsAsync(user, s => s.GetRequiredService<ReadAppErrors>(), new AppErrorsAsk(app, page));

        public Task<Result<int>> ClearAsync(Guid user, Guid app, string? fingerprint = null) => AsAsync(user, s => s.GetRequiredService<ClearAppErrors>(), new AppErrorsClear(app, fingerprint));

        public async Task SweepAsync()
        {
            await using var scope = Host.Centre.Kit.App.Services.CreateAsyncScope();
            var requests = scope.ServiceProvider.GetRequiredService<RequestScope>();
            Assert.True((await requests.Run(scope.ServiceProvider.GetRequiredService<SweepAppErrors>(), default(None), CancellationToken.None)).Ok);
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static string Fp(int i) => i.ToString("x16");

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps()
    {
        await using var r = await Reports.StartAsync();
        var mapped = r.Host.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/apps/errors"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).ToList();
        Assert.Equal(ErrorPaths.RawDoors.Select(d => (d.Method, d.Path)).ToList(), mapped);
    }

    [Fact]
    public async Task Without_a_key_with_a_wrong_one_or_with_a_key_that_lacks_the_right_or_is_revoked_the_door_is_closed_and_nothing_is_stored()
    {
        await using var r = await Reports.StartAsync();
        var body = JsonSerializer.Serialize(new { reports = new[] { r.Report() } });
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.SendAsync(body, noKey: true)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.SendAsync(body, key: "wrong")).Status);
        var noRight = await r.SendAsync(body, key: r.KeyNoRight);          // an older link without report stays valid for everything else; here it has no right
        Assert.Equal(HttpStatusCode.Unauthorized, noRight.Status);
        Assert.Equal("unauthorized", noRight.Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.SendAsync(body, key: r.KeyRevoked)).Status);
        Assert.Equal(0, await r.CountAsync());
    }

    [Fact]
    public async Task A_good_call_is_202_and_reports_of_one_group_add_up_with_the_first_time_kept()
    {
        await using var r = await Reports.StartAsync();
        var first = r.Now.AddHours(-3);
        var one = await r.SendAsync([r.Report(("firstTime", first.ToString("O")), ("time", first.ToString("O")), ("count", 3), ("appVersion", "1.0.0"))]);
        Assert.Equal(HttpStatusCode.Accepted, one.Status);
        Assert.Equal((1, 0), (one.Taken, one.Dropped));

        var later = r.Now.AddMinutes(-5);
        var two = await r.SendAsync([r.Report(("firstTime", later.ToString("O")), ("time", later.ToString("O")), ("count", 4), ("appVersion", "1.1.0"))]);
        Assert.Equal(HttpStatusCode.Accepted, two.Status);

        Assert.Equal(1, await r.CountAsync());
        var group = (await r.ReadAsync(OldInstall.OwnerId, r.App)).Value.Groups.Single();
        Assert.Equal(7, group.Count);
        Assert.Equal(first.ToUnixTimeSeconds(), group.FirstSeen.ToUnixTimeSeconds());          // first_seen stays
        Assert.Equal(later.ToUnixTimeSeconds(), group.LastSeen.ToUnixTimeSeconds());
        Assert.Equal("1.1.0", group.AppVersion);          // the newest report gives the versions
        Assert.Equal("/items", group.Path);
        Assert.Equal(3, group.Frames.Count);

        // two reports of one group in one call are one group too, and another app's group of the same fingerprint is its own
        var both = await r.SendAsync([r.Report(("fingerprint", Fp(2)), ("count", 2)), r.Report(("fingerprint", Fp(2)), ("count", 5))]);
        Assert.Equal((2, 0), (both.Taken, both.Dropped));
        Assert.Equal(7, await r.CountAsync("select count from app_errors where fingerprint = $1", Fp(2)));
        await r.SendAsync([r.Report()], r.KeyOther);
        Assert.Equal(3, await r.CountAsync());
        Assert.Equal(1, await r.CountAsync("select count from app_errors where app_id = $1", r.Other));
    }

    [Fact]
    public async Task A_bad_frame_drops_that_report_alone_and_the_others_are_kept()
    {
        await using var r = await Reports.StartAsync();
        var answer = await r.SendAsync([
            r.Report(("fingerprint", Fp(1))),
            r.Report(("fingerprint", Fp(2)), ("frames", new[] { "Todo.Items.Load:12", "bad frame with spaces:3" })),
            r.Report(("fingerprint", Fp(3)), ("status", 404), ("kind", "status"), ("frames", Array.Empty<string>()), ("source", null), ("path", "/api/x")),
        ]);
        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
        Assert.Equal((2, 1), (answer.Taken, answer.Dropped));
        Assert.Equal([Fp(1), Fp(3)], await r.Host.Centre.Data.QueryAsync("select fingerprint from app_errors order by fingerprint", x => x.GetString(0), CancellationToken.None));
    }

    public static TheoryData<string, string, object?> BadFields => new()
    {
        { "a kind that is none of the two", "kind", "error" },
        { "no kind", "kind", null },
        { "a fingerprint in capitals", "fingerprint", "0123456789ABCDEF" },
        { "a fingerprint too short", "fingerprint", "0123456789abcde" },
        { "a fingerprint too long", "fingerprint", "0123456789abcdef0" },
        { "a path that does not start with a slash", "path", "items" },
        { "a path with a query", "path", "/items?token=abc" },
        { "a path with a fragment", "path", "/items#top" },
        { "a path with an invisible character", "path", "/it\u200Bems" },
        { "a type that is free text", "type", "boom: it went wrong" },
        { "a type that starts with a digit", "type", "1Type" },
        { "a type with a space", "type", "System.Exception message" },
        { "a type with an invisible character", "type", "System.Exce\u200Bption" },
        { "a source that is free text", "source", "the items page" },
        { "a source with a line separator", "source", "Items\u2028Load" },
        { "a version with a space", "appVersion", "1.2.3 beta" },
        { "a version with an invisible character", "baseVersion", "2.0.1\u200B" },
        { "a version with a letter outside ASCII", "appVersion", "1.2.3\u00E9" },
        { "a path over 200 characters", "path", "/" + new string('a', 200) },
        { "a type over 200 characters", "type", new string('T', 201) },
        { "an empty type", "type", "" },
        { "a source over 200 characters", "source", new string('S', 201) },
        { "an app version over 50 characters", "appVersion", new string('1', 51) },
        { "a base version over 50 characters", "baseVersion", new string('1', 51) },
        { "no app version", "appVersion", null },
        { "a count of 0", "count", 0 },
        { "a count over a million", "count", 1_000_001 },
        { "a count that is no number", "count", "3" },
        { "a count with a fraction", "count", 1.5 },
        { "a status of 99", "status", 99 },
        { "a status that is a text", "status", "404" },
        { "a time that is no time", "time", "yesterday" },
        { "no first time", "firstTime", null },
        { "frames that are no list", "frames", "Todo.Items.Load:12" },
        { "more than 20 frames", "frames", Enumerable.Repeat("Todo.Items.Load:12", 21).ToArray() },
        { "a frame over 300 characters", "frames", new[] { new string('a', 299) + ":1" } },
        { "a frame without a line", "frames", new[] { "Todo.Items.Load" } },
        { "a frame with a path in it", "frames", new[] { "/home/user/Todo.cs:12" } },
        { "a frame with a line break at its end", "frames", new[] { "Todo.Items.Load:12\n" } },
        { "a frame that is no text", "frames", new object[] { 12 } },
    };

    [Theory]
    [MemberData(nameof(BadFields))]
    public async Task A_report_that_is_wrong_in_one_field_is_dropped_alone(string why, string field, object? value)
    {
        await using var r = await Reports.StartAsync();
        var answer = await r.SendAsync([r.Report(("fingerprint", Fp(1))), r.Report(("fingerprint", Fp(2)), (field, value))]);
        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
        Assert.True((answer.Taken, answer.Dropped) == (1, 1), why);
        Assert.Equal(1, await r.CountAsync());
    }

    [Fact]
    public async Task The_limits_that_are_still_good_are_taken_and_a_future_time_is_taken_as_now()
    {
        await using var r = await Reports.StartAsync();
        var edge = r.Report(("fingerprint", Fp(1)), ("frames", Enumerable.Repeat(new string('a', 298) + ":1", 20).ToArray()), ("path", "/" + new string('p', 199)), ("type", new string('T', 200)), ("source", new string('S', 200)),
            ("appVersion", new string('1', 50)), ("count", 1_000_000), ("status", 599));
        var future = r.Report(("fingerprint", Fp(2)), ("time", r.Now.AddYears(1).ToString("O")), ("firstTime", r.Now.AddYears(2).ToString("O")));
        var answer = await r.SendAsync([edge, future]);
        Assert.Equal((2, 0), (answer.Taken, answer.Dropped));
        var seen = (await r.ReadAsync(OldInstall.OwnerId, r.App)).Value.Groups.Single(g => g.Fingerprint == Fp(2));
        Assert.True(seen.LastSeen <= r.Now && seen.FirstSeen <= r.Now);
    }

    [Fact]
    public async Task A_type_name_as_the_runtime_writes_it_and_an_http_status_are_taken()
    {
        await using var r = await Reports.StartAsync();
        var answer = await r.SendAsync([
            r.Report(("fingerprint", Fp(1)), ("type", "System.Collections.Generic.List`1[[System.String]]"), ("source", "Todo.Items+Nested`2")),
            r.Report(("fingerprint", Fp(2)), ("kind", "status"), ("type", "http.404"), ("status", 404), ("source", null)),
            r.Report(("fingerprint", Fp(3)), ("type", "Todo.Items.<Load>d__3"), ("source", "_Items")),
        ]);
        Assert.Equal((3, 0), (answer.Taken, answer.Dropped));
    }

    [Fact]
    public async Task Times_are_clamped_to_the_last_30_days_and_a_time_of_year_one_is_stored_clamped_and_reads_back()
    {
        await using var r = await Reports.StartAsync();
        var answer = await r.SendAsync([
            r.Report(("fingerprint", Fp(1)), ("firstTime", "0001-01-01T00:00:00Z"), ("time", "0001-01-01T00:00:00Z")),
            r.Report(("fingerprint", Fp(2)), ("firstTime", r.Now.AddDays(-31).ToString("O")), ("time", r.Now.AddDays(-29).ToString("O"))),
            r.Report(("fingerprint", Fp(3)), ("firstTime", "9999-12-31T23:59:59Z"), ("time", "9999-12-31T23:59:59Z")),
        ]);
        Assert.Equal((3, 0), (answer.Taken, answer.Dropped));
        var groups = (await r.ReadAsync(OldInstall.OwnerId, r.App)).Value.Groups;
        var oldest = r.Now.AddDays(-30).ToUnixTimeSeconds();
        var one = groups.Single(g => g.Fingerprint == Fp(1));
        Assert.Equal((oldest, oldest), (one.FirstSeen.ToUnixTimeSeconds(), one.LastSeen.ToUnixTimeSeconds()));
        var two = groups.Single(g => g.Fingerprint == Fp(2));
        Assert.Equal((oldest, r.Now.AddDays(-29).ToUnixTimeSeconds()), (two.FirstSeen.ToUnixTimeSeconds(), two.LastSeen.ToUnixTimeSeconds()));
        var three = groups.Single(g => g.Fingerprint == Fp(3));
        Assert.Equal((r.Now.ToUnixTimeSeconds(), r.Now.ToUnixTimeSeconds()), (three.FirstSeen.ToUnixTimeSeconds(), three.LastSeen.ToUnixTimeSeconds()));
    }

    [Fact]
    public async Task A_body_that_is_not_a_list_of_reports_is_400_and_reports_past_the_fiftieth_are_dropped_and_counted()
    {
        await using var r = await Reports.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await r.SendAsync("not json")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.SendAsync("[]")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.SendAsync("{\"reports\":{}}")).Status);
        var many = await r.SendAsync(Enumerable.Range(0, 51).Select(i => r.Report(("fingerprint", Fp(i)))));
        Assert.Equal(HttpStatusCode.Accepted, many.Status);
        Assert.Equal((50, 1), (many.Taken, many.Dropped));
        Assert.Equal(50, await r.CountAsync());
    }

    [Fact]
    public async Task A_body_over_64_KB_is_refused_with_413_and_nothing_is_stored()
    {
        await using var r = await Reports.StartAsync();
        var big = JsonSerializer.Serialize(new { reports = new[] { r.Report() }, padding = new string('x', 70 * 1024) });
        var answer = await r.SendAsync(big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.Status);
        Assert.Equal("request_too_large", answer.Code);
        Assert.Equal(0, await r.CountAsync());
        // 50 reports of a size an app really sends are below the cap
        var full = await r.SendAsync(Enumerable.Range(0, 50).Select(i => r.Report(("fingerprint", Fp(i)), ("frames", Enumerable.Repeat(new string('a', 58) + ":1", 10).ToArray()))));
        Assert.Equal(HttpStatusCode.Accepted, full.Status);
    }

    [Fact]
    public async Task A_413_counts_toward_the_limit_of_calls()
    {
        await using var r = await Reports.StartAsync();
        var big = JsonSerializer.Serialize(new { reports = new[] { r.Report() }, padding = new string('x', 70 * 1024) });
        for (var i = 0; i < ErrorPaths.CallsPerHour; i++) Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await r.SendAsync(big)).Status);
        var good = JsonSerializer.Serialize(new { reports = new[] { r.Report() } });
        Assert.Equal(HttpStatusCode.TooManyRequests, (await r.SendAsync(good)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await r.SendAsync(good, key: r.KeyOther)).Status);          // the other link has its own count
        // a wrong key's oversized body counts for nobody
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await r.SendAsync(big, key: "wrong")).Status);
    }

    [Fact]
    public async Task After_120_calls_an_hour_a_link_gets_429_and_another_link_and_a_later_hour_do_not()
    {
        await using var r = await Reports.StartAsync();
        var body = JsonSerializer.Serialize(new { reports = new[] { r.Report() } });
        for (var i = 0; i < ErrorPaths.CallsPerHour; i++) Assert.Equal(HttpStatusCode.Accepted, (await r.SendAsync(body)).Status);
        var over = await r.SendAsync(body);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.Status);
        Assert.Equal("rate_limited", over.Code);
        Assert.NotNull(over.RetryAfter);
        Assert.Equal(HttpStatusCode.Accepted, (await r.SendAsync(body, key: r.KeyOther)).Status);          // the limit is per link
        r.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Accepted, (await r.SendAsync(body)).Status);
        Assert.Equal(ErrorPaths.CallsPerHour + 1, await r.CountAsync("select count from app_errors where app_id = $1", r.App));
    }

    [Fact]
    public async Task An_app_keeps_at_most_500_groups_and_the_oldest_last_seen_goes_first()
    {
        await using var r = await Reports.StartAsync();
        var start = r.Now.AddHours(-2);
        // 10 calls of 50 groups: the group i was last seen i seconds after the start
        for (var call = 0; call < 10; call++)
            Assert.Equal(50, (await r.SendAsync(Enumerable.Range(call * 50, 50).Select(i => r.Report(("fingerprint", Fp(i)), ("firstTime", start.AddSeconds(i).ToString("O")), ("time", start.AddSeconds(i).ToString("O")))))).Taken);
        Assert.Equal(500, await r.CountAsync());
        await r.SendAsync([r.Report(("fingerprint", Fp(1000)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))], r.KeyOther);          // another app's groups never count
        Assert.Equal(500, await r.CountAsync("select count(*) from app_errors where app_id = $1", r.App));

        // one new group: the oldest (the first of the first call) goes, the new one stays
        await r.SendAsync([r.Report(("fingerprint", Fp(500)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))]);
        Assert.Equal(500, await r.CountAsync("select count(*) from app_errors where app_id = $1", r.App));
        Assert.Equal(0, await r.CountAsync("select count(*) from app_errors where app_id = $1 and fingerprint = $2", r.App, Fp(0)));
        Assert.Equal(1, await r.CountAsync("select count(*) from app_errors where app_id = $1 and fingerprint = $2", r.App, Fp(1)));
        Assert.Equal(1, await r.CountAsync("select count(*) from app_errors where app_id = $1 and fingerprint = $2", r.App, Fp(500)));

        // a group seen again is no longer the oldest: the second of the old ones is seen now, so the next new group takes the third's place
        await r.SendAsync([r.Report(("fingerprint", Fp(1)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))]);
        await r.SendAsync([r.Report(("fingerprint", Fp(501)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))]);
        Assert.Equal(1, await r.CountAsync("select count(*) from app_errors where app_id = $1 and fingerprint = $2", r.App, Fp(1)));
        Assert.Equal(0, await r.CountAsync("select count(*) from app_errors where app_id = $1 and fingerprint = $2", r.App, Fp(2)));
        Assert.Equal(500, await r.CountAsync("select count(*) from app_errors where app_id = $1", r.App));
    }

    [Fact]
    public async Task The_daily_sweep_deletes_groups_not_seen_for_30_days_and_keeps_the_others()
    {
        await using var r = await Reports.StartAsync();
        await r.SendAsync([r.Report(("fingerprint", Fp(1))), r.Report(("fingerprint", Fp(2)))]);
        r.Clock.Advance(TimeSpan.FromDays(20));
        await r.SendAsync([r.Report(("fingerprint", Fp(2)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O"))), r.Report(("fingerprint", Fp(3)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))], r.KeyOther);
        await r.SweepAsync();
        Assert.Equal(4, await r.CountAsync());          // nothing is 30 days old yet
        r.Clock.Advance(TimeSpan.FromDays(11));          // the two groups of the first call were last seen 31 days ago, the two of the second 11 days ago
        await r.SendAsync([r.Report(("fingerprint", Fp(2)), ("firstTime", r.Now.ToString("O")), ("time", r.Now.ToString("O")))]);          // seen again: this one stays
        await r.SweepAsync();
        Assert.Equal(new[] { (r.App, Fp(2)), (r.Other, Fp(2)), (r.Other, Fp(3)) }.Order().ToList(),
            (await r.Host.Centre.Data.QueryAsync("select app_id, fingerprint from app_errors", x => (x.GetGuid(0), x.GetString(1)), CancellationToken.None)).Order().ToList());
    }

    [Fact]
    public async Task Only_the_owner_reads_and_clears_a_member_and_an_administrator_who_is_not_the_owner_are_refused()
    {
        await using var r = await Reports.StartAsync();
        await r.SendAsync(Enumerable.Range(0, 30).Select(i => r.Report(("fingerprint", Fp(i)), ("time", r.Now.AddSeconds(-i).ToString("O")), ("firstTime", r.Now.AddSeconds(-i).ToString("O")))));
        await r.SendAsync([r.Report()], r.KeyOther);

        var page1 = await r.ReadAsync(OldInstall.OwnerId, r.App);
        Assert.True(page1.Ok);
        Assert.Equal((30, 25, 1), (page1.Value.Total, page1.Value.Groups.Count, page1.Value.Page));
        Assert.Equal(Fp(0), page1.Value.Groups[0].Fingerprint);          // newest last_seen first
        Assert.Equal(Enumerable.Range(0, 25).Select(Fp), page1.Value.Groups.Select(g => g.Fingerprint));
        var page2 = await r.ReadAsync(OldInstall.OwnerId, r.App, 2);
        Assert.Equal(Enumerable.Range(25, 5).Select(Fp), page2.Value.Groups.Select(g => g.Fingerprint));
        Assert.Empty((await r.ReadAsync(OldInstall.OwnerId, r.App, 3)).Value.Groups);
        Assert.Equal("app_missing", (await r.ReadAsync(OldInstall.OwnerId, Guid.NewGuid())).Error!.Code.Split('.').Last());

        // the member of the made-up install has no admin role: refused by the permission; as an administrator who is not the owner: refused as not the owner
        Assert.False((await r.ReadAsync(OldInstall.MemberId, r.App)).Ok);
        Assert.False((await r.ClearAsync(OldInstall.MemberId, r.App)).Ok);
        await r.Host.Data.ExecAsync("update users set roles = array['admin'] where id = $1", OldInstall.MemberId);
        Assert.Equal("hub.owner_only", (await r.ReadAsync(OldInstall.MemberId, r.App)).Error!.Code);
        Assert.Equal("hub.owner_only", (await r.ClearAsync(OldInstall.MemberId, r.App)).Error!.Code);
        Assert.Equal(31, await r.CountAsync());
    }

    [Fact]
    public async Task The_owner_clears_one_group_or_all_of_one_app_and_never_another_apps()
    {
        await using var r = await Reports.StartAsync();
        await r.SendAsync([r.Report(("fingerprint", Fp(1))), r.Report(("fingerprint", Fp(2)))]);
        await r.SendAsync([r.Report(("fingerprint", Fp(1)))], r.KeyOther);

        Assert.Equal(1, (await r.ClearAsync(OldInstall.OwnerId, r.App, Fp(1))).Value);
        Assert.Equal(0, (await r.ClearAsync(OldInstall.OwnerId, r.App, Fp(1))).Value);          // a group that is not there is no fault
        Assert.Equal(2, await r.CountAsync());
        Assert.Equal("errors.bad_fingerprint", (await r.ClearAsync(OldInstall.OwnerId, r.App, "XYZ")).Error!.Code);
        Assert.Equal("errors.app_missing", (await r.ClearAsync(OldInstall.OwnerId, Guid.NewGuid())).Error!.Code);
        Assert.Equal(1, (await r.ClearAsync(OldInstall.OwnerId, r.App)).Value);
        Assert.Equal(1, await r.CountAsync());
        Assert.Equal(1, await r.CountAsync("select count(*) from app_errors where app_id = $1", r.Other));
        // the history says which app and how many, never a report
        Assert.Equal(3, await r.CountAsync("select count(*) from account_audit where event = 'errors.clear' and detail not like '%Exception%'"));
    }

    [Fact]
    public async Task Nothing_is_stored_beyond_the_fields_of_a_report()
    {
        await using var r = await Reports.StartAsync();
        var columns = await r.Host.Centre.Data.QueryAsync("select column_name from information_schema.columns where table_schema = current_schema() and table_name = 'app_errors' order by column_name", x => x.GetString(0), CancellationToken.None);
        Assert.Equal(new[] { "app_id", "app_version", "base_version", "count", "fingerprint", "first_seen", "frames", "kind", "last_seen", "path", "source", "status", "type" }, columns);
        // an unknown field of a newer app is ignored, not stored
        var answer = await r.SendAsync([r.Report(("userId", Guid.NewGuid()), ("ip", "192.0.2.9"), ("message", "boom"))]);
        Assert.Equal((1, 0), (answer.Taken, answer.Dropped));
        Assert.Equal(0, await r.CountAsync("select count(*) from app_errors where type like '%192.0.2.9%' or source like '%boom%' or path like '%boom%'"));
    }

    [Fact]
    public async Task A_link_that_ends_takes_its_groups_with_it()
    {
        await using var r = await Reports.StartAsync();
        await r.SendAsync([r.Report()]);
        Assert.Equal(1, await r.CountAsync());
        await r.Host.Data.ExecAsync("delete from connected_apps where id = $1", r.App);
        Assert.Equal(0, await r.CountAsync());
    }
}
