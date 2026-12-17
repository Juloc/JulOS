using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Hosts;
using JulOS.Links;

namespace JulOS.Tests.Hosts;

/// <summary>The agent door for apps (decision 57, docs/AGENT-DOOR.md) against a made-up agent: who may knock, whose machine it is, that a request arrives at the agent unchanged and as nothing but a <c>req</c> frame, the shape refusals, the timeout and the two limits.</summary>
public class AgentForwardTests
{
    private sealed class World : IAsyncDisposable
    {
        public HostsHost H = null!;
        public string Key = ConnectRules.NewKey(), KeyHosts = ConnectRules.NewKey();
        public Guid AliceSub, BobSub, Host;
        public (Guid Agent, Guid Hosts) AppId;
        public const string ClientName = "Test Forward App";
        public string Token = "";

        public static async Task<World> StartAsync(bool agent = true)
        {
            var w = new World { H = await HostsHost.StartAsync() };
            var a = await w.Link("https://a.example.com", w.Key, "agent");
            var b = await w.Link("https://b.example.com", w.KeyHosts, "hosts");
            w.AliceSub = await w.SubOf(w.H.Alice.Id);
            w.BobSub = await w.SubOf(w.H.Bob.Id);
            // the two apps are signed in through one client of the centre; Alice and Bob hold a role in it, a third person (made by a test) does not (the door serves people with a role in the calling app)
            await w.GiveRole(w.H.Alice.Id);
            await w.GiveRole(w.H.Bob.Id);
            w.AppId = (a, b);
            w.Host = await w.H.AddHostAsync(w.H.Alice.Id, "Test Desktop");
            if (agent) w.Token = await w.H.AddAgentAsync(w.H.Alice.Id, w.Host, legacy: true);          // the plain test agent is a single agent of before the roles: it answers both kinds of path
            return w;
        }

        private async Task<Guid> Link(string origin, string key, string scope)
        {
            var id = Guid.NewGuid();
            await H.Kit.Data.ExecAsync(
                "insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'An app', $3, $4, $5, now(), 'app', 'http://localhost')", CancellationToken.None, id, origin, origin + "/connect/back", new[] { scope }, ConnectRules.Hash(key));
            // the sign-in client of the link (one for both apps of this world)
            await H.Kit.Data.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, roles) values ('55555555-0000-4000-8000-0000000000f1', $1, 'forward-test', 'made-up-hash', array['https://a.example.com/cb'], array['user']) on conflict do nothing", CancellationToken.None, ClientName);
            await H.Kit.Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, '55555555-0000-4000-8000-0000000000f1', 'forward', $2)", CancellationToken.None, id, origin);
            return id;
        }

        public Task GiveRole(Guid user) => H.Kit.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ('55555555-0000-4000-8000-0000000000f1', $1, 'user') on conflict do nothing", CancellationToken.None, user);

        public Task<Guid> SubOfAsync(Guid user) => SubOf(user);

        private async Task<Guid> SubOf(Guid user)
        {
            await H.Kit.Data.ExecAsync("insert into person_sub (user_id) values ($1) on conflict do nothing", CancellationToken.None, user);
            return (await H.Kit.Data.ScalarAsync<Guid>("select sub from person_sub where user_id = $1", CancellationToken.None, user))!;
        }

        public async Task<(HttpStatusCode Status, JsonElement Body, string? RetryAfter)> PostAsync(object? body, Guid? host = null, string? key = null, Guid? sub = null, bool noSub = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/v1/hosts/{host ?? Host}/request") { Content = new StringContent(body is string s ? s : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? Key));
            if (!noSub) request.Headers.TryAddWithoutValidation(PersonSubsHeader, (sub ?? AliceSub).ToString());
            using var response = await H.Kit.Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default, response.Headers.TryGetValues("Retry-After", out var ra) ? ra.First() : null);
        }

        public ValueTask DisposeAsync() => H.DisposeAsync();
    }

    private static string SourceTexts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "JulOS", "Texts"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "JulOS", "Texts");
    }

    private const string PersonSubsHeader = "X-JulOS-Person";

    private static string Code((HttpStatusCode Status, JsonElement Body, string? RetryAfter) a) => a.Body.GetProperty("error").GetProperty("code").GetString()!;

    /// <summary>A made-up agent on the link: it keeps every frame the server sends and answers each <c>req</c> with what <paramref name="answer"/> says (null: it stays silent).</summary>
    private sealed class FakeAgent : IDisposable
    {
        public readonly WebSocket Ws;
        public readonly List<JsonElement> Frames = [];
        private readonly Func<JsonElement, (int Status, object? Body)?> _answer;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        private FakeAgent(WebSocket ws, Func<JsonElement, (int, object?)?> answer) { Ws = ws; _answer = answer; _loop = Task.Run(Loop); }

        public static async Task<FakeAgent> ConnectAsync(World w, Func<JsonElement, (int, object?)?> answer, string? token = null, string[]? caps = null, string? role = null)
        {
            var ws = await w.H.ConnectAsync(token ?? w.Token);
            Assert.Equal("welcome", await HostsHost.HelloAsync(ws, caps: caps, role: role));
            return new FakeAgent(ws, answer);
        }

        private async Task Loop()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (true)
                {
                    var r = await Ws.ReceiveAsync(buffer, _stop.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    var frame = JsonDocument.Parse(buffer.AsMemory(0, r.Count)).RootElement.Clone();
                    lock (Frames) Frames.Add(frame);
                    if (frame.GetProperty("t").GetString() == "req" && _answer(frame) is { } a)
                        await HostsHost.SendAsync(Ws, new { t = "res", id = frame.GetProperty("id").GetInt32(), status = a.Status, body = a.Body });
                }
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
        }

        public List<JsonElement> Seen() { lock (Frames) return [.. Frames]; }

        public void Dispose() { _stop.Cancel(); try { _loop.Wait(1000); } catch (AggregateException) { } Ws.Dispose(); }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition());
    }

    private static object Ask(string method = "GET", string path = "/v1/host/sysinfo", object? body = null, int? timeout = null) =>
        new Dictionary<string, object?> { ["method"] = method, ["path"] = path, ["body"] = body, ["timeout"] = timeout }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public async Task The_scope_agent_is_offered_with_its_text_in_both_languages_and_only_a_key_that_holds_it_opens_the_door()
    {
        Assert.Contains(LinkRules.Scopes, s => s.Key == "agent" && s.TextKey == "connect.scope.agent");
        Assert.Contains("agent", LinkRules.Offered);
        foreach (var lang in new[] { "de", "en" })
            Assert.Contains("connect.scope.agent = ", await File.ReadAllTextAsync(Path.Combine(SourceTexts(), lang + ".txt")));
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => (200, new { ok = true }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostAsync(Ask(), key: "wrong")).Status);
        Assert.True((await w.PostAsync(Ask(), key: w.KeyHosts)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);          // the right hosts is not the right agent
        Assert.Equal(HttpStatusCode.OK, (await w.PostAsync(Ask())).Status);
        Assert.Single(agent.Seen(), f => f.GetProperty("t").GetString() == "req");
    }

    [Fact]
    public async Task A_machine_of_another_person_an_unknown_machine_and_an_unknown_person_are_not_reachable_and_the_agent_hears_nothing()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => (200, new { }));
        var other = await w.PostAsync(Ask(), sub: w.BobSub);
        Assert.Equal(HttpStatusCode.NotFound, other.Status);
        Assert.Equal("not_found", Code(other));
        var unknown = await w.PostAsync(Ask(), host: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(other.Body.ToString(), unknown.Body.ToString());          // the same answer, so a host id tells nothing
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), sub: Guid.NewGuid())));
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), noSub: true)));
        await Task.Delay(100);
        Assert.DoesNotContain(agent.Seen(), f => f.GetProperty("t").GetString() == "req");
    }

    [Fact]
    public async Task A_machine_without_an_agent_is_no_agent_and_one_whose_agent_is_not_connected_is_offline()
    {
        await using var w = await World.StartAsync(agent: false);
        var none = await w.PostAsync(Ask());
        Assert.Equal((HttpStatusCode.Conflict, "no_agent"), (none.Status, Code(none)));
        await w.H.AddAgentAsync(w.H.Alice.Id, w.Host);
        var off = await w.PostAsync(Ask());
        Assert.Equal((HttpStatusCode.Conflict, "agent_offline"), (off.Status, Code(off)));
    }

    private static List<string> Paths(FakeAgent a) => [.. a.Seen().Where(f => f.GetProperty("t").GetString() == "req").Select(f => f.GetProperty("path").GetString()!)];

    [Fact]
    public async Task Two_agents_of_one_machine_each_get_their_own_requests_by_path_and_the_desktop_agent_never_hears_of_a_host_request()
    {
        await using var w = await World.StartAsync(agent: false);
        var hostToken = await w.H.AddAgentAsync(w.H.Alice.Id, w.Host, "0.14.0", "linux-host", "host");
        var deskToken = await w.H.AddAgentAsync(w.H.Alice.Id, w.Host, "0.14.0", "linux-x11", "desktop");
        using var service = await FakeAgent.ConnectAsync(w, _ => (200, new { from = "service" }), hostToken, ["host", "sysinfo"], "host");
        using var session = await FakeAgent.ConnectAsync(w, _ => (200, new { from = "session" }), deskToken, ["desktop"], "desktop");

        var sys = await w.PostAsync(Ask("GET", "/v1/host/sysinfo"));
        var write = await w.PostAsync(Ask("POST", "/v1/host/files/write", new { path = "/etc/x" }));
        var windows = await w.PostAsync(Ask("GET", "/v1/windows"));
        var launch = await w.PostAsync(Ask("POST", "/v1/apps/launch", new { id = "a" }));
        Assert.Equal("service", sys.Body.GetProperty("body").GetProperty("from").GetString());
        Assert.Equal("service", write.Body.GetProperty("body").GetProperty("from").GetString());
        Assert.Equal("session", windows.Body.GetProperty("body").GetProperty("from").GetString());
        Assert.Equal("session", launch.Body.GetProperty("body").GetProperty("from").GetString());
        Assert.Equal(["/v1/host/sysinfo", "/v1/host/files/write"], Paths(service));
        Assert.Equal(["/v1/windows", "/v1/apps/launch"], Paths(session));          // not one /v1/host/ request reached the session
    }

    [Fact]
    public async Task A_desktop_role_agent_alone_gets_no_host_request_even_when_it_claims_the_word_host_but_an_old_single_agent_does()
    {
        await using var w = await World.StartAsync(agent: false);
        var deskToken = await w.H.AddAgentAsync(w.H.Alice.Id, w.Host, "0.14.0", "linux-x11", "desktop");
        using (var session = await FakeAgent.ConnectAsync(w, _ => (200, new { }), deskToken, ["desktop", "host", "sysinfo"], "desktop"))          // a new enrolment, so not legacy: it claims host words and gets nothing
        {
            var no = await w.PostAsync(Ask("GET", "/v1/host/sysinfo"));
            Assert.Equal((HttpStatusCode.Conflict, "agent_offline"), (no.Status, Code(no)));
            Assert.Equal(HttpStatusCode.OK, (await w.PostAsync(Ask("GET", "/v1/windows"))).Status);
            Assert.Equal(["/v1/windows"], Paths(session));
        }
        // a legacy agent (enrolled before the roles, 0.7 to 0.13: one agent for both) is asked for both while the machine has no host agent row of its own
        await using var old = await World.StartAsync(agent: false);
        var oldToken = await old.H.AddAgentAsync(old.H.Alice.Id, old.Host, "0.13.0", "linux-x11", "desktop", legacy: true);
        using var single = await FakeAgent.ConnectAsync(old, _ => (200, new { }), oldToken, ["desktop", "host", "sysinfo"], null);
        Assert.Equal(HttpStatusCode.OK, (await old.PostAsync(Ask("GET", "/v1/host/sysinfo"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await old.PostAsync(Ask("GET", "/v1/windows"))).Status);
        Assert.Equal(["/v1/host/sysinfo", "/v1/windows"], Paths(single));
        // once the machine has a host agent row the fallback ends, even while that agent is offline
        await old.H.AddAgentAsync(old.H.Alice.Id, old.Host, "0.14.0", "linux-host", "host");
        var gone = await old.PostAsync(Ask("GET", "/v1/host/sysinfo"));
        Assert.Equal((HttpStatusCode.Conflict, "agent_offline"), (gone.Status, Code(gone)));
        Assert.Equal(["/v1/host/sysinfo", "/v1/windows"], Paths(single));          // nothing new reached the legacy agent
        // and one without the word is not asked in the other one's place
        await using var hostOnly = await World.StartAsync(agent: false);
        var hostToken = await hostOnly.H.AddAgentAsync(hostOnly.H.Alice.Id, hostOnly.Host, "0.14.0", "linux-host", "host");
        using var service = await FakeAgent.ConnectAsync(hostOnly, _ => (200, new { }), hostToken, ["host", "sysinfo"], "host");
        var windows = await hostOnly.PostAsync(Ask("GET", "/v1/windows"));
        Assert.Equal((HttpStatusCode.Conflict, "agent_offline"), (windows.Status, Code(windows)));
        Assert.Empty(Paths(service));
    }

    [Fact]
    public async Task A_request_arrives_at_the_agent_unchanged_as_one_req_frame_and_the_answer_comes_back_unchanged()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, f => f.GetProperty("method").GetString() == "GET" ? (200, new { items = new[] { 1, 2 }, name = "Test" }) : (409, new { error = "busy", job = 7 }));
        var get = await w.PostAsync(Ask("GET", "/v1/host/updates?limit=5"));
        Assert.Equal(HttpStatusCode.OK, get.Status);
        Assert.Equal(200, get.Body.GetProperty("status").GetInt32());
        Assert.Equal("""{"items":[1,2],"name":"Test"}""", get.Body.GetProperty("body").GetRawText());
        var post = await w.PostAsync(Ask("POST", "/v1/host/action", new { action = "restart", args = new[] { "a", "b" }, n = 1.5 }));
        Assert.Equal(HttpStatusCode.OK, post.Status);          // an agent's 409 is its answer, the door's own status stays 200
        Assert.Equal(409, post.Body.GetProperty("status").GetInt32());
        Assert.Equal("""{"error":"busy","job":7}""", post.Body.GetProperty("body").GetRawText());
        var frames = agent.Seen().Where(f => f.GetProperty("t").GetString() != "welcome").ToList();
        Assert.All(frames, f => Assert.Equal("req", f.GetProperty("t").GetString()));          // nothing but req: no update, no put, no pull
        Assert.Equal(2, frames.Count);
        Assert.Equal(("GET", "/v1/host/updates?limit=5", false), (frames[0].GetProperty("method").GetString(), frames[0].GetProperty("path").GetString(), frames[0].TryGetProperty("body", out _)));
        Assert.Equal(("POST", "/v1/host/action"), (frames[1].GetProperty("method").GetString(), frames[1].GetProperty("path").GetString()));
        Assert.Equal("""{"action":"restart","args":["a","b"],"n":1.5}""", frames[1].GetProperty("body").GetRawText());
        foreach (var m in new[] { "PUT", "DELETE" }) Assert.Equal(HttpStatusCode.OK, (await w.PostAsync(Ask(m, "/v1/x"))).Status);
    }

    [Fact]
    public async Task A_request_of_a_wrong_shape_is_refused_before_it_reaches_the_agent()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => (200, new { }));
        var cases = new (object Body, string Code)[]
        {
            (Ask("PATCH"), "bad_method"), (Ask("get"), "bad_method"), (Ask("HEAD"), "bad_method"), (new { path = "/v1/x" }, "bad_method"),
            (Ask(path: "/api/x"), "bad_path"), (Ask(path: "v1/x"), "bad_path"), (Ask(path: "/v1"), "bad_path"), (Ask(path: "/v1/../x"), "bad_path"), (Ask(path: "/v1//x"), "bad_path"),
            (Ask(path: "/v1/x#frag"), "bad_path"), (Ask(path: "/v1/a b"), "bad_path"), (Ask(path: "/v1/a\tb"), "bad_path"), (Ask(path: "/v1/ä"), "bad_path"), (Ask(path: "/v1/" + new string('a', 509)), "bad_path"),
            (Ask(body: new string('x', 256 * 1024)), "bad_body"),
            (Ask(timeout: 0), "bad_timeout"), (Ask(timeout: 121), "bad_timeout"), (new { method = "GET", path = "/v1/x", timeout = "5" }, "bad_timeout"),
        };
        foreach (var (body, code) in cases)
        {
            var a = await w.PostAsync(body);
            Assert.Equal(HttpStatusCode.BadRequest, a.Status);
            Assert.Equal(code, Code(a));
        }
        Assert.Equal("bad_request", Code(await w.PostAsync("not json")));
        Assert.Equal("bad_request", Code(await w.PostAsync("[1]")));
        Assert.Equal(HttpStatusCode.OK, (await w.PostAsync(Ask(path: "/v1/" + new string('a', 508)))).Status);          // exactly 512 is allowed
        await Task.Delay(100);
        Assert.Single(agent.Seen(), f => f.GetProperty("t").GetString() == "req");
        // a body far over the cap is refused by the door before it is read
        using var big = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/v1/hosts/{w.Host}/request") { Content = new StringContent(JsonSerializer.Serialize(Ask(body: new string('x', 400_000))), Encoding.UTF8, "application/json") };
        big.Headers.TryAddWithoutValidation("Authorization", "Bearer " + w.Key);
        big.Headers.TryAddWithoutValidation(PersonSubsHeader, w.AliceSub.ToString());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await w.H.Kit.Client.SendAsync(big)).StatusCode);
    }

    /// <summary>The agent's answer written by hand, with the letters as they are (UTF-8, two bytes each), so the size on the link is the size of the text and not of an escaped form.</summary>
    private static async Task SendAnswerAsync(WebSocket ws, int id, string body) =>
        await ws.SendAsync(Encoding.UTF8.GetBytes("{\"t\":\"res\",\"id\":" + id + ",\"status\":200,\"body\":" + body + "}"), WebSocketMessageType.Text, true, CancellationToken.None);

    [Fact]
    public async Task The_limit_of_an_answer_counts_bytes_so_a_body_of_two_byte_letters_is_too_large_at_half_the_characters()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => null);
        // {"s":"..."} is eight bytes around the letters; "ä" is two bytes in UTF-8 and one character
        async Task<(HttpStatusCode Status, JsonElement Body, string? RetryAfter)> Ask(int letters)
        {
            var before = agent.Seen().Count(f => f.GetProperty("t").GetString() == "req");
            var post = w.PostAsync(AgentForwardTests.Ask());
            await WaitAsync(() => agent.Seen().Count(f => f.GetProperty("t").GetString() == "req") == before + 1);
            var id = agent.Seen().Last(f => f.GetProperty("t").GetString() == "req").GetProperty("id").GetInt32();
            await SendAnswerAsync(agent.Ws, id, "{\"s\":\"" + new string('ä', letters) + "\"}");
            return await post;
        }
        var fits = await Ask(299_996);          // exactly 600,000 bytes: 299,996 characters of text
        Assert.Equal(HttpStatusCode.OK, fits.Status);
        var tooBig = await Ask(299_997);          // 600,002 bytes, still far below 600,000 characters
        Assert.Equal((HttpStatusCode.BadGateway, "agent_bad_answer"), (tooBig.Status, Code(tooBig)));
        var wide = await Ask(400_000);          // 800 kB on the link: over the limit of the answer, under the limit of the message
        Assert.Equal((HttpStatusCode.BadGateway, "agent_bad_answer"), (wide.Status, Code(wide)));
        Assert.Equal(HttpStatusCode.OK, (await Ask(10)).Status);          // the link is still there
    }

    [Fact]
    public async Task An_agent_that_does_not_answer_in_time_is_a_504()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => null);
        var a = await w.PostAsync(Ask(timeout: 1));
        Assert.Equal((HttpStatusCode.GatewayTimeout, "agent_timeout"), (a.Status, Code(a)));
    }

    [Fact]
    public async Task At_most_eight_requests_to_one_machine_run_at_once_and_the_ninth_is_refused_not_queued()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => null);
        var running = Enumerable.Range(0, 8).Select(_ => w.PostAsync(Ask(timeout: 20))).ToList();
        await WaitAsync(() => agent.Seen().Count(f => f.GetProperty("t").GetString() == "req") == 8);
        var ninth = await w.PostAsync(Ask(timeout: 20));
        Assert.Equal((HttpStatusCode.TooManyRequests, "busy"), (ninth.Status, Code(ninth)));
        Assert.Equal(8, agent.Seen().Count(f => f.GetProperty("t").GetString() == "req"));
        // the agent answers one: a place is free again
        var first = agent.Seen().First(f => f.GetProperty("t").GetString() == "req");
        await HostsHost.SendAsync(agent.Ws, new { t = "res", id = first.GetProperty("id").GetInt32(), status = 200, body = new { } });
        await WaitAsync(() => running.Any(t => t.IsCompleted));
        await Task.Delay(100);
        var again = w.PostAsync(Ask(timeout: 1));
        await WaitAsync(() => agent.Seen().Count(f => f.GetProperty("t").GetString() == "req") == 9);
        Assert.Equal(HttpStatusCode.GatewayTimeout, (await again).Status);
        foreach (var f in agent.Seen().Where(f => f.GetProperty("t").GetString() == "req").Skip(1).Take(7)) await HostsHost.SendAsync(agent.Ws, new { t = "res", id = f.GetProperty("id").GetInt32(), status = 200, body = new { } });
        await Task.WhenAll(running);
    }

    [Fact]
    public async Task A_person_without_a_role_in_the_calling_app_is_not_found_and_one_with_a_role_is_reached()
    {
        await using var w = await World.StartAsync();
        using var agent = await FakeAgent.ConnectAsync(w, _ => (200, new { ok = true }));
        var carol = await w.H.Kit.AddPersonAsync("test-carol", "member");
        // Carol owns a machine and has an agent on it, but holds no role in the calling app
        var host = await w.H.AddHostAsync(carol.Id, "Carol Desktop");
        await w.H.AddAgentAsync(carol.Id, host, legacy: true);
        var carolSub = await w.SubOfAsync(carol.Id);
        var no = await w.PostAsync(Ask(), host: host, sub: carolSub);
        Assert.Equal((HttpStatusCode.NotFound, "unknown_person"), (no.Status, Code(no)));
        Assert.Equal(Code(await w.PostAsync(Ask(), sub: Guid.NewGuid())), Code(no));          // the same answer as for a person who does not exist
        // a role the app does not offer any more counts for nothing, and so does a client that is switched off
        await w.H.Kit.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ('55555555-0000-4000-8000-0000000000f1', $1, 'gone')", CancellationToken.None, carol.Id);
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), host: host, sub: carolSub)));
        await w.H.Kit.Data.ExecAsync("update oidc_roles set role = 'user' where user_id = $1", CancellationToken.None, carol.Id);
        Assert.Equal("agent_offline", Code(await w.PostAsync(Ask(), host: host, sub: carolSub)));          // with a role she is past the person check (her agent is not connected)
        await w.H.Kit.Data.ExecAsync("update oidc_apps set enabled = false where client_id = 'forward-test'", CancellationToken.None);
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), sub: w.AliceSub)));
        await w.H.Kit.Data.ExecAsync("update oidc_apps set enabled = true where client_id = 'forward-test'", CancellationToken.None);
        // Alice holds a role: the request goes through
        Assert.Equal(HttpStatusCode.OK, (await w.PostAsync(Ask(), sub: w.AliceSub)).Status);
        // the other app of this world has the same client, but a person has to be in the app whose KEY calls: an app with no sign-in client serves nobody
        await w.H.Kit.Data.ExecAsync("update app_links set oidc_app_id = null where connected_app_id = $1", CancellationToken.None, w.AppId.Agent);
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), sub: w.AliceSub)));
        Assert.Equal(1, agent.Seen().Count(f => f.GetProperty("t").GetString() == "req"));          // only Alice's request reached the agent
    }

    [Fact]
    public async Task The_owner_of_the_centre_reaches_their_machine_without_a_row_of_roles_and_another_administrator_does_not()
    {
        await using var w = await World.StartAsync();
        // the owner holds admin in every app without a row of oidc_roles, and the centre gives the owner none (hub.owner_role): the door must not ask for one
        var owner = await w.H.Kit.AddPersonAsync("test-owner", "admin");
        var other = await w.H.Kit.AddPersonAsync("test-admin", "admin");
        await w.H.Kit.Data.ExecAsync("insert into instance_settings (key, value) values ('oidc.owner', to_jsonb($1::text)) on conflict (key) do update set value = excluded.value", CancellationToken.None, owner.Id.ToString());
        var ownerHost = await w.H.AddHostAsync(owner.Id, "Owner Server");
        await w.H.AddAgentAsync(owner.Id, ownerHost, legacy: true);
        var otherHost = await w.H.AddHostAsync(other.Id, "Admin Server");
        await w.H.AddAgentAsync(other.Id, otherHost, legacy: true);
        var ownerSub = await w.SubOfAsync(owner.Id);
        var otherSub = await w.SubOfAsync(other.Id);
        Assert.Equal(0L, (await w.H.Kit.Data.ScalarAsync<long>("select count(*) from oidc_roles where user_id = $1", CancellationToken.None, owner.Id))!);
        Assert.Equal("agent_offline", Code(await w.PostAsync(Ask(), host: ownerHost, sub: ownerSub)));          // past the person check (the agent is not connected)
        // another administrator of JulOS is not the owner: with no role in the app the answer is the one for a person who does not exist
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), host: otherHost, sub: otherSub)));
        // the owner reaches only their own machines
        Assert.Equal("not_found", Code(await w.PostAsync(Ask(), host: otherHost, sub: ownerSub)));
        // a switched-off client and a link without a sign-in client serve nobody, not the owner either
        await w.H.Kit.Data.ExecAsync("update oidc_apps set enabled = false where client_id = 'forward-test'", CancellationToken.None);
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), host: ownerHost, sub: ownerSub)));
        await w.H.Kit.Data.ExecAsync("update oidc_apps set enabled = true where client_id = 'forward-test'", CancellationToken.None);
        await w.H.Kit.Data.ExecAsync("update app_links set oidc_app_id = null where connected_app_id = $1", CancellationToken.None, w.AppId.Agent);
        Assert.Equal("unknown_person", Code(await w.PostAsync(Ask(), host: ownerHost, sub: ownerSub)));
    }

    [Fact]
    public async Task One_app_key_may_send_120_requests_a_minute()
    {
        await using var w = await World.StartAsync();          // an agent row but no link: the cheap 409 shows how far a request got
        for (var i = 0; i < 120; i++) Assert.Equal("agent_offline", Code(await w.PostAsync(Ask())));
        var limited = await w.PostAsync(Ask());
        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited"), (limited.Status, Code(limited)));
        Assert.NotNull(limited.RetryAfter);
    }

    [Fact]
    public async Task The_lists_of_the_door_are_what_the_host_maps_and_the_pure_rules_hold()
    {
        await using var w = await World.StartAsync();
        var mapped = w.H.Kit.App.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(HostPaths.ForwardPrefix))
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).ToList();
        Assert.Equal(HostPaths.ForwardDoors.Select(d => (d.Method, d.Path)).ToList(), mapped);
        Assert.Contains(JulOSHost.Options.Doors, d => d.Prefix == HostPaths.ForwardPrefix);
        Assert.Equal(TimeSpan.FromSeconds(30), AgentForwardRules.Timeout(null));
        Assert.Null(AgentForwardRules.Timeout(0));
    }
}
