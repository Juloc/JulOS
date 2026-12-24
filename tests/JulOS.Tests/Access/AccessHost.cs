using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;

namespace JulOS.Tests.Access;

/// <summary>
/// The way people come into an app (steps 3d and 3e, decisions 28 and 29) through the real pages on the imported made-up install: the owner, a member of the first app, a second app with its own roles and the helpers that do what a person does (a post with the press of "Really?" of the
/// owner, the two steps of an invitation and of a registration with a real code of the authenticator, the way to an app's tokens). Nobody here is real, every password is a throwaway (SEC-06).
/// </summary>
internal sealed partial class AccessHost : IAsyncDisposable
{
    public const string Password = "Zebra-cloud-ticket-4821-throwaway";
    public const string SecondClient = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", SecondReturn = "https://second.example.com/cb";
    public static readonly Guid SecondId = Guid.Parse("55555555-0000-4000-8000-0000000000a2");

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")] private static partial Regex Secret();
    [GeneratedRegex("""/invite/([A-Za-z0-9_-]+)""")] private static partial Regex Link();

    public IssuerHost Host { get; private set; } = null!;
    public string Owner { get; private set; } = "";
    public string Member { get; private set; } = "";

    public sealed record R(HttpStatusCode Status, string Html, string? Location, string? Session, string? Cache = null);

    public static async Task<AccessHost> StartAsync()
    {
        var a = new AccessHost { Host = await IssuerHost.StartAsync() };
        await a.Host.Data.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, roles) values ($1, 'Second App', $2, 'seed-filler-hash', $3, array['admin', 'member', 'viewer'])", CancellationToken.None,
            SecondId, SecondClient, new[] { SecondReturn });
        a.Owner = await a.Host.SessionOfAsync(OldInstall.OwnerId);
        a.Member = await a.Host.SessionOfAsync(OldInstall.MemberId);
        return a;
    }

    public async Task<R> GetAsync(string path, string? session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Accept-Language", "en");
        return await ReadAsync(request);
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
        return await ReadAsync(request);
    }

    private async Task<R> ReadAsync(HttpRequestMessage request)
    {
        using var response = await Host.Client.SendAsync(request);
        var prefix = Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=";
        var session = response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.Select(c => c.Split(';')[0]).FirstOrDefault(c => c.StartsWith(prefix, StringComparison.Ordinal)) : null;
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString, session is null || session.Length == prefix.Length ? null : session[prefix.Length..], response.Headers.CacheControl?.ToString());
    }

    // ---- the owner's steps ----

    public Task<R> OwnerPostAsync(string path, params (string, string)[] fields) => PostAsync(path, Owner, OldInstall.OwnerId, fields);

    public async Task SetModeAsync(Guid app, string mode, string role = "")
    {
        var done = await OwnerPostAsync($"/centre/apps/{app}/registration", ("mode", mode), ("default_role", role));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
    }

    public static string Field(Guid app) => "app." + app.ToString("N");

    /// <summary>The token of the link an invitation page shows after its post.</summary>
    public static string TokenOf(R made)
    {
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var m = Link().Match(made.Html.Replace("<wbr>", ""));          // the base breaks a long line at marks that are never copied
        Assert.True(m.Success, "no link in the page: " + made.Html);
        return m.Groups[1].Value;
    }

    // ---- what a stranger or an invited person does ----

    private string CodeOf(string secret) => Totp.Hotp(Base32.Decode(secret), Host.Clock.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);

    /// <summary>The two steps behind an invitation link. Gives the session of the person.</summary>
    public async Task<string> FinishInviteAsync(string token)
    {
        var first = await PostAsync("/invite/" + token, null, null, ("password", Password));
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var secret = Secret().Match(first.Html).Groups[1].Value.Replace(" ", "");
        Assert.NotEmpty(secret);
        var done = await PostAsync("/invite/" + token, null, null, ("step", "2"), ("saved", "1"), ("totp", CodeOf(secret)));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        return done.Session!;
    }

    /// <summary>The two steps of a registration for an app (the hint is its client id). Gives the answer of the second step, or of the first when that one was refused.</summary>
    public async Task<R> RegisterAsync(string name, string? hint)
    {
        var fields = new List<(string, string)> { ("user", name), ("password", Password) };
        if (hint is not null) fields.Add(("for", hint));
        var first = await PostAsync("/register", null, null, [.. fields]);
        if (first.Status != HttpStatusCode.OK) return first;
        var secret = Secret().Match(first.Html).Groups[1].Value.Replace(" ", "");
        var second = new List<(string, string)> { ("step", "2"), ("user", name), ("totp", CodeOf(secret)), ("saved", "1") };
        if (hint is not null) second.Add(("for", hint));
        return await PostAsync("/register", null, null, [.. second]);
    }

    // ---- what an app asks of the centre ----

    /// <summary>Where the centre sends a person who comes from the app: back with a code, or to the page "no access".</summary>
    public async Task<string> AuthorizeAsync(string session, string clientId, string redirect) => await Host.VisitAsync(Host.AuthorizeUrl(clientId: clientId, redirect: redirect), session);

    public Task<string> ToFirstAppAsync(string session) => AuthorizeAsync(session, OldInstall.AppClientId, OldInstall.AppReturn);

    public Task<string> ToSecondAppAsync(string session) => AuthorizeAsync(session, SecondClient, SecondReturn);

    public async Task<List<string>> RolesOfAsync(string name) =>
        await Host.Data.QueryAsync("select a.name || '=' || r.role from oidc_roles r join oidc_apps a on a.id = r.app_id join users u on u.id = r.user_id where u.name = $1 order by 1", r => r.GetString(0), CancellationToken.None, name);

    public async Task<string?> StateOfAsync(string name) => await Host.Data.ScalarAsync<string>("select state from users where name = $1", CancellationToken.None, name);

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
