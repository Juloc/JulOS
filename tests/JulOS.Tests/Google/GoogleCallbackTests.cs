using System.Collections.Concurrent;
using System.Net;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Google;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JulOS.Tests.Google;

/// <summary>
/// The one return address (decision 145, <c>GET /outside/google/callback</c>): public, no cookie, the row taken in one statement, the target only from the row, one use, and no code or state in any log, history or error page. Every code and state is made up.
/// </summary>
public class GoogleCallbackTests
{
    private sealed record Back(HttpStatusCode Status, string? Location, string Html, HttpResponseMessage Message);

    private static async Task<Back> CallbackAsync(GoogleWorld w, string query, Action<HttpRequestMessage>? change = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, GooglePaths.CallbackPath + query);
        request.Headers.Add("Accept", "text/html");
        request.Headers.Add("Accept-Language", "en");
        change?.Invoke(request);
        var response = await w.Host.Centre.Client.SendAsync(request);
        return new(response.StatusCode, response.Headers.Location?.OriginalString, await response.Content.ReadAsStringAsync(), response);
    }

    private static string Query(string state, string code = "4/0Af-made-up_code") => "?state=" + state + "&code=" + Uri.EscapeDataString(code);

    private static async Task<string> StartedAsync(GoogleWorld w, string origin = GoogleWorld.Todo, string? key = null)
    {
        var state = GoogleWorld.NewState();
        Assert.Equal(HttpStatusCode.OK, (await w.StartAsync(state, origin, key)).Status);
        return state;
    }

    private static void NoRedirect(Back back, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        Assert.Equal(status, back.Status);
        Assert.Null(back.Location);
        Assert.DoesNotContain("http-equiv=\"refresh\"", back.Html);
        Assert.Equal("no-store", back.Message.Headers.CacheControl?.ToString());
        Assert.Equal("no-referrer", back.Message.Headers.GetValues("Referrer-Policy").Single());
        Assert.False(back.Message.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task The_callback_goes_to_the_rows_origin_although_the_request_carries_another_one_in_any_form()
    {
        await using var w = await GoogleWorld.StartAsync();
        var state = await StartedAsync(w);
        var back = await CallbackAsync(w, Query(state) + "&scope=openid&authuser=0&origin=https%3A%2F%2Fevil.example.com&redirect_uri=https%3A%2F%2Fevil.example.com%2Fx&next=//evil.example.com", r =>
        {
            r.Headers.Host = "evil.example.com";
            r.Headers.Referrer = new Uri("https://evil.example.com/");
            r.Headers.Add("Origin", "https://evil.example.com");
            r.Headers.Add("Forwarded", "host=evil.example.com;proto=http");
            r.Headers.Add("X-Forwarded-Host", "evil.example.com");
            r.Headers.Add("X-Forwarded-Proto", "http");
            r.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + w.Host.Owner);
        });
        Assert.Equal(HttpStatusCode.SeeOther, back.Status);
        Assert.Equal(GoogleWorld.Todo + "/outside/google/callback?state=" + state + "&code=" + Uri.EscapeDataString("4/0Af-made-up_code"), back.Location);
        Assert.Equal("no-store", back.Message.Headers.CacheControl?.ToString());
        Assert.Equal("no-referrer", back.Message.Headers.GetValues("Referrer-Policy").Single());
        Assert.False(back.Message.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Any_error_of_Google_goes_on_as_denied_and_nothing_else()
    {
        await using var w = await GoogleWorld.StartAsync();
        var state = await StartedAsync(w, GoogleWorld.Notes, w.KeyNotes);
        var back = await CallbackAsync(w, "?state=" + state + "&error=admin_policy_enforced&error_description=words%20of%20Google");
        Assert.Equal(HttpStatusCode.SeeOther, back.Status);
        Assert.Equal(GoogleWorld.Notes + "/outside/google/callback?state=" + state + "&error=denied", back.Location);
    }

    [Fact]
    public async Task A_used_an_expired_and_an_unknown_state_give_no_redirect()
    {
        await using var w = await GoogleWorld.StartAsync();
        var used = await StartedAsync(w);
        Assert.Equal(HttpStatusCode.SeeOther, (await CallbackAsync(w, Query(used))).Status);
        NoRedirect(await CallbackAsync(w, Query(used)));

        var expired = await StartedAsync(w);
        w.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(10));          // ten minutes are over at exactly ten minutes
        NoRedirect(await CallbackAsync(w, Query(expired)));

        NoRedirect(await CallbackAsync(w, Query(GoogleWorld.NewState())));

        var almost = await StartedAsync(w);
        w.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(9.9));
        Assert.Equal(HttpStatusCode.SeeOther, (await CallbackAsync(w, Query(almost))).Status);
    }

    [Fact]
    public async Task Two_callbacks_at_once_one_wins()
    {
        await using var w = await GoogleWorld.StartAsync();
        for (var round = 0; round < 3; round++)
        {
            var state = await StartedAsync(w);
            var both = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CallbackAsync(w, Query(state))));
            Assert.Equal(1, both.Count(b => b.Status == HttpStatusCode.SeeOther));
            Assert.Equal(5, both.Count(b => b.Status == HttpStatusCode.BadRequest && b.Location is null));
        }
    }

    [Fact]
    public async Task A_link_removed_or_its_right_taken_away_between_start_and_return_gives_no_redirect()
    {
        await using var w = await GoogleWorld.StartAsync();
        var data = w.Host.Centre.Data;

        var revoked = await StartedAsync(w);
        await data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", CancellationToken.None, w.TodoId);
        NoRedirect(await CallbackAsync(w, Query(revoked)));
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_returns"));          // taken all the same: one use
        await data.ExecAsync("update connected_apps set revoked_at = null where id = $1", CancellationToken.None, w.TodoId);
        NoRedirect(await CallbackAsync(w, Query(revoked)));

        var noRight = await StartedAsync(w);
        await data.ExecAsync("update connected_apps set scopes = $2 where id = $1", CancellationToken.None, w.TodoId, new[] { "report" });
        NoRedirect(await CallbackAsync(w, Query(noRight)));
        await data.ExecAsync("update connected_apps set scopes = $2 where id = $1", CancellationToken.None, w.TodoId, new[] { "google" });

        var moved = await StartedAsync(w);
        await data.ExecAsync("update connected_apps set origin = 'https://moved.example.com' where id = $1", CancellationToken.None, w.TodoId);
        NoRedirect(await CallbackAsync(w, Query(moved)));

        var removed = await StartedAsync(w, GoogleWorld.Notes, w.KeyNotes);
        await data.ExecAsync("delete from connected_apps where id = $1", CancellationToken.None, w.NotesId);
        NoRedirect(await CallbackAsync(w, Query(removed)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?code=4%2Fx")]
    [InlineData("?state={s}")]
    [InlineData("?state={s}&code=")]
    [InlineData("?state={s}&code=a&code=b")]
    [InlineData("?state={s}&state={s}&code=a")]
    [InlineData("?state={s}&code=a&error=access_denied")]
    [InlineData("?state={s}&error=a&error=b")]
    [InlineData("?state={s}&error=")]
    [InlineData("?state={s}&code=has%20space")]
    [InlineData("?state={s}&code=line%0Abreak")]
    [InlineData("?state={s}x&code=a")]
    [InlineData("?state=short&code=a")]
    [InlineData("?state={s}&code={long}")]
    public async Task Anything_doubled_missing_both_or_of_another_shape_is_the_plain_error_page_and_the_row_stays(string query)
    {
        await using var w = await GoogleWorld.StartAsync();
        var state = await StartedAsync(w);
        NoRedirect(await CallbackAsync(w, query.Replace("{s}", state).Replace("{long}", new string('a', GoogleRules.MaxCode + 1))));
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from google_returns"));
        var longest = await CallbackAsync(w, Query(state, new string('a', GoogleRules.MaxCode)));          // and the longest code still goes
        Assert.Equal(HttpStatusCode.SeeOther, longest.Status);
    }

    [Fact]
    public async Task Http_targets_only_for_this_machine()
    {
        await using var w = await GoogleWorld.StartAsync();
        var key = ConnectRules.NewKey();
        await w.ConnectAsync("http://localhost:8123", key, "Local", "google");
        var state = await StartedAsync(w, "http://localhost:8123", key);
        Assert.StartsWith("http://localhost:8123/outside/google/callback?state=", (await CallbackAsync(w, Query(state))).Location);

        var plain = ConnectRules.NewKey();
        var id = await w.ConnectAsync("http://192.0.2.10", plain, "Plain", "google");
        var refused = await w.StartAsync(GoogleWorld.NewState(), "http://192.0.2.10", plain);
        Assert.Equal("origin", refused.Code);
        // even a row that says so (written past the door) is not gone to
        var forged = GoogleWorld.NewState();
        await w.Host.Centre.Data.ExecAsync("insert into google_returns (state_hash, connected_app_id, origin, created_at, expires_at) values ($1, $2, 'http://192.0.2.10', now(), now() + interval '1 day')",
            CancellationToken.None, ConnectRules.Hash(forged), id);
        NoRedirect(await CallbackAsync(w, Query(forged)));

        Assert.Null(GoogleRules.Target("http://example.com", state, "a"));
        Assert.Null(GoogleRules.Target("ftp://localhost", state, "a"));
        Assert.Null(GoogleRules.Target("https://example.com/path", state, "a"));
        Assert.Equal("https://example.com/outside/google/callback?state=s&code=a%26x%3D1", GoogleRules.Target("https://example.com", "s", "a&x=1"));
    }

    [Fact]
    public async Task One_address_may_come_30_times_a_minute()
    {
        await using var w = await GoogleWorld.StartAsync();
        for (var i = 0; i < GooglePaths.CallbacksPerMinute; i++) NoRedirect(await CallbackAsync(w, Query(GoogleWorld.NewState())));
        var state = await StartedAsync(w);
        var over = await CallbackAsync(w, Query(state));
        NoRedirect(over, HttpStatusCode.TooManyRequests);
        Assert.True(over.Message.Headers.Contains("Retry-After"));
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from google_returns"));
    }

    /// <summary>Every line any logger of the app writes, with what the filters let through (the same ones the console has), the scope values and the exception text.</summary>
    private sealed class Lines : ILoggerProvider, ISupportExternalScope
    {
        public readonly ConcurrentQueue<string> All = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public ILogger CreateLogger(string category) => new One(this, category);

        public void SetScopeProvider(IExternalScopeProvider scopes) => _scopes = scopes;

        public void Dispose() { }

        private sealed class One(Lines owner, string category) : ILogger
        {
            public IDisposable? BeginScope<T>(T state) where T : notnull => owner._scopes.Push(state);

            public bool IsEnabled(LogLevel level) => level != LogLevel.None;

            public void Log<T>(LogLevel level, EventId id, T state, Exception? error, Func<T, Exception?, string> format)
            {
                var text = level + " " + category + " " + format(state, error) + " " + error;
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs) text += " " + string.Join(' ', pairs.Select(p => p.Key + "=" + p.Value));
                owner._scopes.ForEachScope((scope, _) =>
                {
                    text += " | " + scope;
                    if (scope is IEnumerable<KeyValuePair<string, object>> more) text += " " + string.Join(' ', more.Select(p => p.Key + "=" + p.Value));
                }, 0);
                owner.All.Enqueue(text);
            }
        }
    }

    [Fact]
    public async Task No_code_or_state_in_the_logs_the_history_or_the_error_page()
    {
        const string code = "4/0Af-CODE-that-must-not-be-written_123456";
        var lines = new Lines();
        await using var w = await GoogleWorld.StartAsync(more: s => s.AddSingleton<ILoggerProvider>(lines));
        var pages = new List<string>();
        var states = new List<string>();

        async Task<string> Next()
        {
            var s = await StartedAsync(w);
            states.Add(s);
            return s;
        }

        var good = await Next();
        Assert.Equal(HttpStatusCode.SeeOther, (await CallbackAsync(w, Query(good, code))).Status);
        pages.Add((await CallbackAsync(w, Query(good, code))).Html);          // used
        pages.Add((await CallbackAsync(w, Query(await Next(), code) + "&code=" + Uri.EscapeDataString(code))).Html);          // doubled
        var dead = await Next();
        await w.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", CancellationToken.None, w.TodoId);
        pages.Add((await CallbackAsync(w, Query(dead, code))).Html);
        await w.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = null where id = $1", CancellationToken.None, w.TodoId);

        // and when something breaks under it: the error boundary writes its line, without the address
        var broken = await Next();
        await w.Host.Centre.Data.ExecAsync("alter table google_returns rename to google_returns_gone", CancellationToken.None);
        var failed = await CallbackAsync(w, Query(broken, code));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.Null(failed.Location);
        pages.Add(failed.Html);

        var log = lines.All.ToList();
        Assert.Contains(log, l => l.Contains("Unexpected error in GET /outside/google/callback"));          // the capture hears the app
        foreach (var secret in states.Append(code).Append(Uri.EscapeDataString(code)).Append("CODE-that-must-not-be-written"))
        {
            Assert.DoesNotContain(log, l => l.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(pages, p => p.Contains(secret, StringComparison.Ordinal));
            Assert.Equal(0, await w.Host.CountAsync("select count(*) from account_audit a where a::text like '%' || $1 || '%'", secret));
        }
        // the request log of the web server, which would hold the whole query, is not written at all
        Assert.DoesNotContain(log, l => l.Contains("?state=", StringComparison.Ordinal) || l.Contains("code=4", StringComparison.Ordinal));
    }
}
