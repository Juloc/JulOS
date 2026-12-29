using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Import;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace JulOS.Tests.Hub;

/// <summary>
/// The new JulOS as a sign-in centre in memory, on the database of a made-up OLD JulOS that was really imported (<see cref="OldInstall"/>, <see cref="ImportAccounts"/>): the apps, roles, signing keys and address come from the import, as they would in production.
/// The clock is steered (<see cref="Clock"/>); the back-channel logout goes to a stand-in (<see cref="AppAnswer"/>, <see cref="Posted"/>) and the delivery is run by hand (<see cref="DeliverAsync"/>) so a test is not left to the worker's timer. Nobody here is real; every secret is throwaway (SEC-06).
/// </summary>
internal sealed class IssuerHost : IAsyncDisposable
{
    public const string Verifier = "verifier-throwaway-0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFG";
    public static readonly string Challenge = IssuerRules.S256(Verifier);

    public AppKit Kit { get; private set; } = null!;
    public OldInstall Old { get; private set; } = null!;
    public ManualTime Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>What the stand-in of an app answers to a logout token (default 204), and what it was sent.</summary>
    public Func<HttpResponseMessage> AppAnswer { get; set; } = () => new HttpResponseMessage(HttpStatusCode.NoContent);
    public List<(Uri Url, string Token)> Posted { get; } = [];
    public List<string> Bodies { get; } = [];

    /// <summary>When set, a logout token is really handed to this handler (another host of the tests) and its answer is the answer of the app.</summary>
    public Func<HttpRequestMessage, Task<HttpResponseMessage>>? Forward { get; set; }

    public HttpClient Client => Kit.Client;
    public NpgsqlDataSource Data => Kit.Data;

    public static async Task<IssuerHost> StartAsync(bool withIssuer = true, Action<IServiceCollection>? more = null, bool hosts = false)
    {
        var host = new IssuerHost { Old = await OldInstall.CreateAsync(AppKit.Database()) };
        if (hosts) await host.Old.AddHostsAsync();          // the machines of the old install (step 6a), imported with the rest
        var dir = Path.Combine(Path.GetTempPath(), "julos-issuer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyFile = Path.Combine(dir, "old-secret.key");
        await File.WriteAllTextAsync(keyFile, OldInstall.OldKey + "\n");
        try
        {
            host.Kit = await AppKit.StartAsync(background: false,
                prepare: async kit => await new ImportAccounts(kit.Data, kit.Connection, new SecretBox(AppKit.Key)).RunAsync(host.Old.Connection, keyFile),
                clock: host.Clock,
                services: s => { more?.Invoke(s); s.AddSingleton(new IssuerHttp { Create = _ => new HttpClient(new Stub(host)) }); });
        }
        finally { Directory.Delete(dir, true); }
        if (!withIssuer) await host.Data.ExecAsync("delete from instance_settings where key = 'oidc.issuer'", CancellationToken.None);
        return host;
    }

    private sealed class Stub(IssuerHost host) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var form = QueryHelpers.ParseQuery(body);
            host.Posted.Add((request.RequestUri!, form.TryGetValue("settings_token", out var settings) ? settings.ToString() : form["logout_token"].ToString()));
            host.Bodies.Add(body);
            if (host.Forward is { } forward)
            {
                var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded") };
                return await forward(copy);
            }
            return host.AppAnswer();
        }
    }

    // ---- people ----

    /// <summary>A real session of an imported person (the cookie's value).</summary>
    public Task<string> SessionOfAsync(Guid userId) => Kit.App.Services.GetRequiredService<SessionStore>().CreateAsync(userId, AppKit.Ip, "test agent");

    // ---- requests ----

    public string AuthorizeUrl(string? challenge = null, string state = "state-1", string nonce = "nonce-1", string? redirect = null, string? clientId = null, string scope = "openid profile", string extra = "") =>
        $"/oidc/authorize?client_id={clientId ?? OldInstall.AppClientId}&redirect_uri={Uri.EscapeDataString(redirect ?? OldInstall.AppReturn)}&response_type=code&scope={Uri.EscapeDataString(scope)}&state={state}&nonce={nonce}" +
        $"&code_challenge={challenge ?? Challenge}&code_challenge_method=S256{extra}";

    /// <summary>The door of the centre as a browser of the app sends the person: with the cookie of the session (or none) and the mark of a visit from another site.</summary>
    public async Task<string> VisitAsync(string url, string? session)
    {
        using var response = await GetAsync(url, session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Target(await response.Content.ReadAsStringAsync());
    }

    public Task<HttpResponseMessage> GetAsync(string url, string? session)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Sec-Fetch-Site", session is null ? "same-site" : "cross-site");      // "same-site" with no cookie: no bounce, so the first answer shows where the person goes
        return Client.SendAsync(request);
    }

    /// <summary>Where a page that moves on by itself (<c>GoOn</c>) goes.</summary>
    public static string Target(string html)
    {
        var m = Regex.Match(html, "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");
        Assert.True(m.Success, "no page that moves on: " + html);
        return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    public static Dictionary<string, string> Query(string url) =>
        QueryHelpers.ParseQuery(new Uri(new Uri("https://x.example.com"), url).Query).ToDictionary(k => k.Key, k => k.Value.ToString());

    public async Task<string> CodeAsync(string session, string? challenge = null, string extra = "")
    {
        var to = await VisitAsync(AuthorizeUrl(challenge, extra: extra), session);
        Assert.StartsWith(OldInstall.AppReturn + "?", to);
        return Query(to)["code"];
    }

    public async Task<HttpResponseMessage> TokenAsync(string? code, string? verifier = Verifier, string redirect = OldInstall.AppReturn, string secret = OldInstall.AppSecret, bool basic = false, string clientId = OldInstall.AppClientId)
    {
        var fields = new List<KeyValuePair<string, string>> { new("grant_type", "authorization_code"), new("redirect_uri", redirect) };
        if (code is not null) fields.Add(new("code", code));
        if (verifier is not null) fields.Add(new("code_verifier", verifier));
        if (!basic) fields.AddRange([new("client_id", clientId), new("client_secret", secret)]);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oidc/token") { Content = new FormUrlEncodedContent(fields) };
        if (basic) request.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
        return await Client.SendAsync(request);
    }

    public record Tokens(string IdToken, string AccessToken);

    /// <summary>The whole way for one person: authorize with a session, then the exchange. Fails the test when it does not end in tokens.</summary>
    public async Task<Tokens> SignInAsync(string session)
    {
        using var response = await TokenAsync(await CodeAsync(session));
        var json = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return new(doc.RootElement.GetProperty("id_token").GetString()!, doc.RootElement.GetProperty("access_token").GetString()!);
    }

    // ---- tokens ----

    public async Task<JsonWebKeySet> JwksAsync() => new(await Client.GetStringAsync("/oidc/jwks"));

    /// <summary>Checks the signature against what the centre publishes at <c>/oidc/jwks</c>, like an app does, and the issuer and audience.</summary>
    public async Task<JsonWebToken> VerifyAsync(string token, bool lifetime = true, string? audience = null, string alg = "ES256")
    {
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = OldInstall.IssuerAddress, ValidAudience = audience ?? OldInstall.AppClientId, IssuerSigningKeys = (await JwksAsync()).GetSigningKeys(),
            ValidAlgorithms = [alg], ValidateLifetime = lifetime,
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        return (JsonWebToken)result.SecurityToken;
    }

    // ---- the worker, by hand ----

    /// <summary>One round of the delivery of the logout tokens (what the worker does every 3 seconds).</summary>
    public async Task<int> DeliverAsync()
    {
        await using var scope = Kit.App.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(scope.ServiceProvider.GetRequiredService<DeliverLogoutTokens>(), default(None), CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    public async Task<long> CountAsync(string sql, params object[] args) => (await Data.ScalarAsync<long>(sql, CancellationToken.None, args))!;

    public async ValueTask DisposeAsync()
    {
        if (Kit is not null) await Kit.DisposeAsync();
        if (Old is not null) await Old.DisposeAsync();
    }
}
