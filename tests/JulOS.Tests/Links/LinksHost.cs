using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Links;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Links;

/// <summary>The AI app as the links see it (<see cref="IAiEntries"/>): entries in memory, with a switch for "not connected" and one for "does not answer when an entry is removed". Nothing leaves the process.</summary>
internal sealed class FakeAi : IAiEntries
{
    public const string Address = "https://ai.example.com";
    public bool Connected { get; set; } = true;
    public bool FailDelete { get; set; }
    public Dictionary<Guid, string> Entries { get; } = [];
    public Dictionary<Guid, string> Keys { get; } = [];
    public List<string> Names { get; } = [];

    public Task<string?> BaseAsync(CancellationToken ct) => Task.FromResult(Connected ? Address : null);

    public Task<AiEntry> CreateAsync(IEnumerable<string> names, CancellationToken ct)
    {
        var name = names.First(n => !Entries.ContainsValue(n));
        var entry = new AiEntry(Guid.NewGuid(), "cak_ai-entry-" + Guid.NewGuid().ToString("N"), Address);
        Entries[entry.Id] = name;
        Keys[entry.Id] = entry.Key;
        Names.Add(name);
        return Task.FromResult(entry);
    }

    public Task RenameAsync(Guid id, string name, CancellationToken ct) { Entries[id] = name; return Task.CompletedTask; }

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        if (FailDelete) throw new AiEntryException("not reachable");
        Entries.Remove(id);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The new JulOS as the granter of the app links (docs/ON-BASE.md step 4) on the imported made-up install: the owner and a member with real sessions, the AI app as a stand-in, and what a person or an app does at the doors, as a browser and an app's server would send it (the consent page,
/// the exchange, the install exchange, the unlink, the page of the install code). Nobody here is real; every code, key and secret is a throwaway (SEC-06).
/// </summary>
internal sealed partial class LinksHost : IAsyncDisposable
{
    public const string TodoOrigin = "https://todo.example.com", TodoReturn = TodoOrigin + "/connect/back", TodoCallback = TodoOrigin + "/signin-callback", TodoBackchannel = TodoOrigin + "/backchannel-logout";

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")] private static partial Regex Secret();
    [GeneratedRegex("jos_inst_[A-Za-z0-9_-]+")] private static partial Regex Code();

    public IssuerHost Centre { get; private set; } = null!;
    public FakeAi Ai { get; } = new();
    /// <summary>The running apps as the grant reads their about (decision 125): no entry is an app that does not answer. A host that wants its own reader registers one after this.</summary>
    public JulOS.Tests.Store.FakeApps Apps { get; } = new();
    public string Owner { get; private set; } = "";
    public string Member { get; private set; } = "";

    public static async Task<LinksHost> StartAsync(bool withIssuer = true, Action<IServiceCollection>? more = null)
    {
        var host = new LinksHost();
        host.Centre = await IssuerHost.StartAsync(withIssuer, s => { s.AddSingleton<IAiEntries>(host.Ai); s.AddSingleton(new JulOS.Desktop.AboutHttp { Create = _ => new HttpClient(host.Apps) }); more?.Invoke(s); });
        host.Owner = await host.Centre.SessionOfAsync(OldInstall.OwnerId);
        host.Member = await host.Centre.SessionOfAsync(OldInstall.MemberId);
        return host;
    }

    public sealed record R(HttpStatusCode Status, string Html, string? Location);

    /// <summary>A file chosen in a page's file drop, as a browser sends it: the page is read, and its token and the confirmation the drop carries are posted with the file.</summary>
    public async Task<R> UploadAsync(string path, string session, byte[] file, string name = "client_secret.json", string confirms = "google.client")
    {
        var page = await GetAsync(path, session);
        var token = Regex.Match(page.Html, "name=\"_token\" value=\"([^\"]*)\"") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : "";
        using var body = new MultipartFormDataContent { { new StringContent(token), "_token" }, { new StringContent(confirms), "_confirms" }, { new ByteArrayContent(file), "file", name } };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        using var response = await Centre.Client.SendAsync(request);
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    public async Task<R> GetAsync(string path, string? session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Accept-Language", "en");
        using var response = await Centre.Client.SendAsync(request);
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    /// <summary>A post as a page's own form sends it; with <paramref name="confirmedBy"/> the person also presses "Really?" when the step asks it (AUTH-15, decision 762); without, the question stays unanswered.</summary>
    public async Task<R> PostAsync(string path, string? session, Guid? confirmedBy, params (string, string)[] fields)
    {
        var answer = await SendAsync(path, session, fields);
        if (confirmedBy is null || !ReallyKit.IsReally(answer.Status, answer.Html)) return answer;
        var (action, question) = ReallyKit.Question(answer.Html);
        return await SendAsync(action, session, question);
    }

    private async Task<R> SendAsync(string path, string? session, (string, string)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        request.Headers.Add("Accept-Language", "en");
        using var response = await Centre.Client.SendAsync(request);
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    // ---- the connect of an app (the consent page and the exchange) ----

    public sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce New() { var v = ConnectRules.Base64Url(RandomNumberGenerator.GetBytes(32)); return new(v, ConnectRules.S256(v)); }
    }

    /// <summary>The address of the consent page as the asking app sends the browser to.</summary>
    public static string ConnectUrl(Pkce p, string want, string app = "Todo", string ret = TodoReturn, string? clientId = "todo", bool newKey = false, bool signin = true, string roles = "admin,member", string? backchannel = TodoBackchannel)
    {
        var q = new List<string> { "app=" + Uri.EscapeDataString(app), "return=" + Uri.EscapeDataString(ret), "want=" + Uri.EscapeDataString(want), "state=" + Uri.EscapeDataString("state-of-the-asking-app-0001"), "code_challenge=" + p.Challenge, "code_challenge_method=S256" };
        if (clientId is not null) q.Add("client_id=" + clientId);
        if (newKey) q.Add("newKey=1");
        if (signin)
        {
            q.Add("signin_redirect=" + Uri.EscapeDataString(TodoCallback));
            q.Add("signin_roles=" + Uri.EscapeDataString(roles));
            q.Add("signin_post_logout=" + Uri.EscapeDataString(TodoOrigin + "/signed-out"));
            if (backchannel is not null) q.Add("signin_backchannel_logout=" + Uri.EscapeDataString(backchannel));
        }
        return "/connect?" + string.Join('&', q);
    }

    /// <summary>The owner opens the consent page, ticks the rights and presses Allow (with the press the step asks for): the code the app's browser comes back with, or null when the page did not move on.</summary>
    public async Task<(R Allowed, string? Code)> AllowAsync(string url, string session, Guid person, params string[] scopes) => await AllowAsync(url, session, person, false, scopes);

    /// <param name="replace">The owner ticks "replace the return address" (an app that was installed has another one).</param>
    public async Task<(R Allowed, string? Code)> AllowAsync(string url, string session, Guid person, bool replace, params string[] scopes)
    {
        var allowed = await PostAsync(url, session, person, [("do", "allow"), .. scopes.Select(s => ("scope_" + s, "1")), .. replace ? [("replace", "1")] : Array.Empty<(string, string)>()]);
        if (allowed.Status != HttpStatusCode.OK || !allowed.Html.Contains("http-equiv=\"refresh\"")) return (allowed, null);
        return (allowed, IssuerHost.Query(IssuerHost.Target(allowed.Html))["code"]);
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> ExchangeAsync(string code, Pkce p, string ret = TodoReturn)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["code"] = code, ["code_verifier"] = p.Verifier, ["return"] = ret });
        return await PostJsonAsync("/api/connect/token", json);
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> InstallAsync(string code, string origin = TodoOrigin)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["grant"] = "install", ["code"] = code, ["origin"] = origin });
        return await PostJsonAsync("/api/connect/token", json);
    }

    private async Task<(HttpStatusCode, JsonElement)> PostJsonAsync(string path, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        using var response = await Centre.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public async Task<HttpStatusCode> UnlinkAsync(string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        using var response = await Centre.Client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>The whole way of a consent: the owner opens the page, allows, the app exchanges the code. The answer of the exchange (200).</summary>
    public async Task<JsonElement> ConnectAsync(string want, bool replace = false, params string[] ticked)
    {
        var p = Pkce.New();
        var url = ConnectUrl(p, want);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(url, Owner)).Status);
        var (allowed, code) = await AllowAsync(url, Owner, OldInstall.OwnerId, replace, ticked.Length == 0 ? want.Split(',') : ticked);
        Assert.True(code is not null, allowed.Html);
        var (status, body) = await ExchangeAsync(code!, p);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    // ---- the owner's page of the install code ----

    public Task<R> IssueAsync(params (string, string)[] fields) => PostAsync("/centre/install", Owner, OldInstall.OwnerId, fields);

    public static (string, string)[] CodeForm(string origin = TodoOrigin, string scopes = "signin,tools", string appId = "todo", string roles = "admin, member", string name = "Todo") =>
    [
        ("origin", origin), ("name", name), ("app_id", appId), .. scopes.Split(',').Select(s => ("scope_" + s, "1")),
        ("signin_redirect", TodoCallback), ("signin_post_logout", TodoOrigin + "/signed-out"), ("signin_roles", roles),
    ];

    /// <summary>The code in the page that shows it once.</summary>
    public static string CodeIn(R made)
    {
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var m = Code().Match(made.Html);
        Assert.True(m.Success, made.Html);
        return m.Value;
    }

    public async Task<string> NewCodeAsync(params (string, string)[] form) => CodeIn(await IssueAsync(form.Length == 0 ? CodeForm() : form));

    /// <summary>A code row as the store's door would write it (step 4 of the plan, not built here): the issuer is a connected app, and it says whether a live link may be replaced.</summary>
    public async Task<string> StoreCodeAsync(Guid issuedBy, bool replace, string origin = TodoOrigin, string scopes = "signin", int minutes = 30)
    {
        var code = LinkRules.NewCode();
        await Centre.Data.ExecAsync("""
            insert into app_install_codes (hash, origin, name, app_id, scopes, signin_redirect, signin_roles, replace, issued_by, created_at, expires_at)
            values ($1, $2, 'Todo', 'todo', $3, $4, 'admin,member', $5, $6, $7, $7 + $8 * interval '1 minute')
            """, CancellationToken.None, LinkRules.Hash(code), origin, scopes.Split(','), TodoCallback, replace, issuedBy, Centre.Clock.GetUtcNow(), minutes);
        return code;
    }

    /// <summary>A connected app of the store: a row of the base with a live key, as the store would hold after it linked itself.</summary>
    public async Task<Guid> StoreAppAsync(string origin = "https://store.example.com")
    {
        var id = Guid.NewGuid();
        await Centre.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'The Store', $3, $4, $5, now(), 'store', $6)",
            CancellationToken.None, id, origin, origin + "/connect/back", new[] { "tools" }, ConnectRules.Hash(ConnectRules.NewKey()), OldInstall.IssuerAddress);
        return id;
    }

    public Task<long> CountAsync(string sql, params object[] args) => Centre.CountAsync(sql, args);

    public Task<T> ScalarAsync<T>(string sql, params object[] args) => Centre.Data.ScalarAsync<T>(sql, CancellationToken.None, args)!;

    public async ValueTask DisposeAsync() => await Centre.DisposeAsync();
}
