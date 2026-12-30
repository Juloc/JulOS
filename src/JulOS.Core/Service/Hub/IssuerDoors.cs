using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace JulOS.Hub;

/// <summary>
/// The public doors of the sign-in centre (docs/ON-BASE.md step 3b; moved from the old <c>OidcEndpoints</c>). They lie outside <c>/api</c> and outside the page pipeline, on the paths the connected apps know (<see cref="IssuerPaths"/>), because an app without a session must reach
/// them: this is the reasoned exception to "every address needs a session" (SEC-03) and they are on the list <see cref="IssuerPaths.RawDoors"/>. Each door guards itself: authorize by the session in the cookie and the exactly registered address, token by secret, code and PKCE,
/// userinfo by the access token, end-session by a hint or a confirmation. They only read the request and write the answer; every rule is a service (<see cref="CheckAuthorizeRequest"/> and its sisters), called through a <see cref="RequestScope"/> as the base's own doors do.
/// There is no CORS: no browser may read these doors from another site.
/// <para>
/// A visit from an app (a cross-site navigation) carries no session cookie (<c>SameSite=Strict</c>, AUTH-02), and a redirect that follows such a visit is cross-site too. So the doors never redirect to a page of ours and never to the app: they answer with a page that moves
/// on by itself (<see cref="GoOn"/>), which starts on our own site, exactly as the base's own doors do. A visit without a cookie is bounced once for the same reason (the mark <see cref="PageAttribute.BounceMark"/>).
/// </para>
/// </summary>
internal static class IssuerDoors
{
    public static void MapIssuerDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(IssuerPaths.Discovery, ctx => Out(ctx, DiscoveryAsync(ctx))).ExcludeFromDescription();
        app.MapGet(IssuerPaths.Jwks, ctx => Out(ctx, JwksAsync(ctx))).ExcludeFromDescription();
        app.MapGet(IssuerPaths.Authorize, AuthorizeAsync).ExcludeFromDescription();
        app.MapPost(IssuerPaths.Token, ctx => Out(ctx, TokenAsync(ctx))).ExcludeFromDescription();
        app.MapGet(IssuerPaths.UserInfo, ctx => Out(ctx, UserInfoAsync(ctx))).ExcludeFromDescription();
        app.MapPost(IssuerPaths.UserInfo, ctx => Out(ctx, UserInfoAsync(ctx))).ExcludeFromDescription();
        app.MapGet(IssuerPaths.EndSession, EndSessionAsync).ExcludeFromDescription();
    }

    // ---- the pieces every door shares ----

    private static async Task Out(HttpContext ctx, Task<IResult> answer) => await (await answer).ExecuteAsync(ctx);

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        // the mark of the browser, as the pages read it: a code notes it (several accounts)
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx) with { Device = DeviceMark.Read(ctx.Request, ctx.RequestServices.GetRequiredService<AppId>()) });
        return scope;
    }

    private static string Address(HttpContext ctx) => ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx).Address;

    private static bool Within(HttpContext ctx, string bucket, int perMinute) => ctx.RequestServices.GetRequiredService<RateLimit>().Allow(bucket, Address(ctx), perMinute, out _);

    /// <summary>A parameter that occurs exactly once (more than once is an error after RFC 6749: none of the values is taken).</summary>
    private static string? One(IEnumerable<KeyValuePair<string, StringValues>> source, string name)
    {
        foreach (var (k, v) in source) if (k == name) return v.Count == 1 ? v[0] : null;
        return null;
    }

    /// <summary>The caller of the session cookie, and the renewed cookie when the session was renewed (as the page pipeline does). Null without a valid session.</summary>
    private static async Task<Caller?> CallerAsync(HttpContext ctx, RequestScope scope)
    {
        var app = ctx.RequestServices.GetRequiredService<AppId>();
        var request = ctx.Request;
        var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(app, request.IsHttps)], ctx.RequestAborted);
        if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, request.IsHttps), fresh, Cookies.Options(request, TimeSpan.FromDays(Cookies.SessionDays)));
        return caller;
    }

    /// <summary>Goes on to an address by a page that moves on by itself (see the class comment). An address the base would not go on to (not https, and not a loopback address) shows the page "not possible" instead: nothing is ever sent to it.</summary>
    private static Task GoAsync(HttpContext ctx, Caller? caller, string url)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!GoOn.Allowed(url)) return GoAsync(ctx, caller, IssuerPaths.Problem + "?c=bad_request");
        return GoOn.WriteAsync(ctx, ctx.RequestServices.GetRequiredService<TextCatalog>().For(caller?.Language, ctx.Request.Headers.AcceptLanguage), url);
    }

    /// <summary>A visit without a cookie that may have come from another site (the browser withheld the cookie) is bounced once through a page of ours; the second request carries the mark. Same rule as <c>PageHost.BounceAsync</c>.</summary>
    private static bool ShouldBounce(HttpRequest request) =>
        !request.Query.ContainsKey(PageAttribute.BounceMark) && !(request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site.ToString() is "same-origin" or "same-site" or "none");

    private static string Here(HttpRequest request, bool dropMark)
    {
        var query = dropMark ? QueryString.Create(request.Query.Where(q => q.Key != PageAttribute.BounceMark)).ToUriComponent() : request.QueryString.ToUriComponent();
        return request.Path.ToUriComponent() + query;
    }

    // ---- JSON answers (the protocol's own: RFC 6749, OpenID Connect) ----

    private sealed class Json(string json, int status, string? cache) : IResult
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.CacheControl = cache ?? "no-store";
            if (cache is null) ctx.Response.Headers.Pragma = "no-cache";      // token answers are never kept
            await ctx.Response.WriteAsync(json, Encoding.UTF8);
        }
    }

    private static IResult Write(Action<Utf8JsonWriter> write, int status = 200, string? cache = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        return new Json(Encoding.UTF8.GetString(ms.ToArray()), status, cache);
    }

    private static IResult ProtocolError(string code, string text, int status) => Write(w => { w.WriteString("error", code); w.WriteString("error_description", text); }, status);

    private static IResult NotSetUp() => ProtocolError("temporarily_unavailable", "Signing in through JulOS is not set up.", 503);

    private static IResult TooMany() => ProtocolError("temporarily_unavailable", "Too many requests.", 429);

    // ---- discovery and keys (public, read only) ----

    private static async Task<IResult> DiscoveryAsync(HttpContext ctx)
    {
        if (!Within(ctx, "oidc-discovery", 120)) return TooMany();
        var r = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadDiscovery>(), default, ctx.RequestAborted);
        if (!r.Ok) return NotSetUp();
        var iss = r.Value.Issuer;
        var aiAzp = r.Value.AiAzp;
        return Write(w =>
        {
            w.WriteString("issuer", iss);
            w.WriteString("authorization_endpoint", iss + IssuerPaths.Authorize);
            w.WriteString("token_endpoint", iss + IssuerPaths.Token);
            w.WriteString("userinfo_endpoint", iss + IssuerPaths.UserInfo);
            w.WriteString("jwks_uri", iss + IssuerPaths.Jwks);
            w.WriteString("end_session_endpoint", iss + IssuerPaths.EndSession);
            // only the display name, for the button "Sign in with ..." of the apps (they read it without a session). No version, no host: /api/about stays behind the session.
            w.WriteString("julos_display_name", "JulOS");
            // the azp of the AI app's statements while an AI app is set (decision 113): an app's tool door pins it for a call that carries the statement alone; no AI app, no field
            if (aiAzp is not null) w.WriteString("julos_ai_azp", aiAzp);
            static void List(Utf8JsonWriter w, string name, params IEnumerable<string> values) { w.WriteStartArray(name); foreach (var v in values) w.WriteStringValue(v); w.WriteEndArray(); }
            List(w, "response_types_supported", "code");
            List(w, "response_modes_supported", "query");
            List(w, "grant_types_supported", "authorization_code", "refresh_token");
            List(w, "subject_types_supported", "public");
            List(w, "id_token_signing_alg_values_supported", r.Value.Algorithms);
            List(w, "scopes_supported", IssuerRules.Openid, IssuerRules.Profile, IssuerRules.Email, IssuerRules.Roles, IssuerRules.OfflineAccess);
            List(w, "token_endpoint_auth_methods_supported", "client_secret_basic", "client_secret_post");
            List(w, "code_challenge_methods_supported", "S256");
            List(w, "claims_supported", "iss", "sub", "aud", "exp", "iat", "auth_time", "nonce", "sid", "amr", "name", "preferred_username", "role", "entitlements", "mat_quotas");
            w.WriteBoolean("backchannel_logout_supported", true);
            w.WriteBoolean("backchannel_logout_session_supported", true);
            w.WriteBoolean("authorization_response_iss_parameter_supported", true);
        }, cache: "public, max-age=300");
    }

    private static async Task<IResult> JwksAsync(HttpContext ctx)
    {
        var r = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadJwks>(), default, ctx.RequestAborted);
        if (!r.Ok) return NotSetUp();
        // only the public parts: kty, crv, x, y for an EC key, kty, n, e for an RSA key. Kept briefly: after a rotation the apps should see the new key soon.
        return Write(w =>
        {
            w.WriteStartArray("keys");
            foreach (var k in r.Value)
            {
                w.WriteStartObject();
                if (k.N is not null) { w.WriteString("kty", "RSA"); w.WriteString("n", k.N); w.WriteString("e", k.E!); }
                else { w.WriteString("kty", "EC"); w.WriteString("crv", "P-256"); w.WriteString("x", k.X!); w.WriteString("y", k.Y!); }
                w.WriteString("use", "sig"); w.WriteString("alg", k.Alg); w.WriteString("kid", k.Kid);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }, cache: "public, max-age=60");
    }

    // ---- authorize ----

    private static async Task AuthorizeAsync(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        // an app that runs in a window of the desk signs in INSIDE that frame: the authorize answers (the page that moves on, a problem) may be framed by JulOS itself, and only by it (SEC-01, decision 89);
        // they hold no button, so a frame cannot click anything here. The sign-in page a visit without a session goes on to stays never framed.
        // the window an app in a cross-site frame of the desk opens passes this door and must keep its opener (decision 759, BaseAppOptions.OpenerPaths); its answers hold no button
        SecurityHeaders.KeepOpener(ctx);
        SecurityHeaders.Apply(ctx, "'self'");
        ctx.Response.Headers.Remove("X-Frame-Options");          // set to DENY by the first pass of the headers; frame-ancestors speaks alone now
        var request = ctx.Request;
        if (!Within(ctx, "oidc-authorize", 120)) { await ProblemAsync(ctx, "too_many"); return; }
        var scope = Scope(ctx);
        var q = request.Query;
        var input = new AuthorizeInput(One(q, "client_id"), One(q, "redirect_uri"), One(q, "response_type"), One(q, "scope"), One(q, "state"), One(q, "nonce"),
            One(q, "code_challenge"), One(q, "code_challenge_method"), One(q, "prompt"), One(q, "max_age"), One(q, "response_mode"));
        var check = await scope.Run(ctx.RequestServices.GetRequiredService<CheckAuthorizeRequest>(), input, ctx.RequestAborted);
        if (!check.Ok) { await ProblemAsync(ctx, "bad_request"); return; }
        switch (check.Value)
        {
            case AuthorizeCheck.Unavailable: await ProblemAsync(ctx, "unavailable"); return;
            case AuthorizeCheck.Error e: await GoAsync(ctx, null, ErrorTo(e.RedirectUri, e.Code, e.Description, e.State, e.Issuer)); return;
            case AuthorizeCheck.Valid v: await ContinueAsync(ctx, scope, v); return;
            default: await ProblemAsync(ctx, "bad_request"); return;     // BadClient: the same page for an unknown app, a blocked app and an address not entered exactly
        }
    }

    private static string ErrorTo(string redirectUri, string code, string text, string? state, string issuer) =>
        IssuerRules.WithQuery(redirectUri, ("error", code), ("error_description", text), ("state", state), ("iss", issuer));

    private static async Task ContinueAsync(HttpContext ctx, RequestScope scope, AuthorizeCheck.Valid v)
    {
        var request = ctx.Request;
        var caller = await CallerAsync(ctx, scope);
        if (caller is null)
        {
            // the bounce comes first, also for prompt=none (decision 114): a visit from another site arrives without the SameSite=Strict cookie, and the second request, from our own page, carries it, so a signed-in person is never told "login_required" by mistake
            if (ShouldBounce(request)) { await GoAsync(ctx, null, Here(request, dropMark: false) + (request.QueryString.HasValue ? "&" : "?") + PageAttribute.BounceMark + "=1"); return; }
            if (v.Silent) { await GoAsync(ctx, null, ErrorTo(v.RedirectUri, "login_required", "No session at JulOS.", v.State, v.Issuer)); return; }
            // the person signs in on the page of the base and comes back to this very request (without the mark)
            await GoAsync(ctx, null, "/sign-in?next=" + Uri.EscapeDataString(Here(request, dropMark: true)));
            return;
        }
        var issued = await scope.Run(ctx.RequestServices.GetRequiredService<IssueAuthorizationCode>(), v, ctx.RequestAborted);
        if (!issued.Ok) { await ProblemAsync(ctx, "bad_request"); return; }
        switch (issued.Value)
        {
            case AuthorizeIssue.Issued i: await GoAsync(ctx, caller, i.Location); break;
            case AuthorizeIssue.Error e: await GoAsync(ctx, caller, e.Location); break;
            default: await GoAsync(ctx, caller, IssuerPaths.NoAccess + "?client_id=" + Uri.EscapeDataString(v.ClientId)); break;
        }
    }

    private static Task ProblemAsync(HttpContext ctx, string code) => GoAsync(ctx, null, IssuerPaths.Problem + "?c=" + code);

    // ---- token ----

    private static async Task<IResult> TokenAsync(HttpContext ctx)
    {
        var limiter = ctx.RequestServices.GetRequiredService<LoginLimiter>();
        var limitKey = "ip:oidc:" + Address(ctx);
        // The lock after wrong logins hits only the wrong ones: whoever has the right secret gets through even then (else whoever knows the address of an app could block its exchange)
        var wait = limiter.Wait(limitKey);
        if (!Within(ctx, "oidc-token", 60)) return TooMany();
        if (!ctx.Request.HasFormContentType) return ProtocolError("invalid_request", "Expected application/x-www-form-urlencoded.", 400);
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 8 * 1024;
        IFormCollection form;
        try { form = await ctx.Request.ReadFormAsync(ctx.RequestAborted); }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException) { return ProtocolError("invalid_request", "The request is too large or not valid.", 400); }

        // the login of the app: client_secret_basic (Authorization: Basic, both parts URL-encoded) or client_secret_post; never both
        string? clientId = One(form, "client_id"), secret = One(form, "client_secret");
        var basic = false;
        if (ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } header)
        {
            if (secret is not null) return ProtocolError("invalid_request", "Only one way for the app to log in.", 400);
            basic = true; clientId = secret = null;
            if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var pair = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
                    var i = pair.IndexOf(':');
                    if (i > 0) { clientId = Uri.UnescapeDataString(pair[..i].Replace('+', ' ')); secret = Uri.UnescapeDataString(pair[(i + 1)..].Replace('+', ' ')); }
                }
                catch (Exception e) when (e is FormatException or UriFormatException) { /* stays empty: invalid_client */ }
            }
            if (One(form, "client_id") is { } bodyId && bodyId != clientId) return ProtocolError("invalid_request", "client_id does not match.", 400);
        }

        var input = new TokenInput(clientId, secret, One(form, "grant_type"), One(form, "code"), One(form, "redirect_uri"), One(form, "code_verifier"), One(form, "refresh_token"), One(form, "scope"));
        // the refresh of a standard client is its own service; every other grant goes to the exchange of a code, which refuses what it does not know
        var result = input.GrantType == "refresh_token"
            ? await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<RefreshAccessToken>(), input, ctx.RequestAborted)
            : await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ExchangeAuthorizationCode>(), input, ctx.RequestAborted);
        if (!result.Ok) return result.Error!.Code == Unavailable.Code ? NotSetUp() : ProtocolError("server_error", "The request could not be carried out.", 500);
        var r = result.Value;
        if (r.Body is { } b)
        {
            limiter.Succeed(limitKey);
            return Write(w =>
            {
                w.WriteString("access_token", b.AccessToken); w.WriteString("token_type", "Bearer"); w.WriteNumber("expires_in", b.ExpiresIn); w.WriteString("id_token", b.IdToken); w.WriteString("scope", b.Scope);
                if (b.RefreshToken is not null) w.WriteString("refresh_token", b.RefreshToken);
            });
        }
        // only wrong logins of the app count (an expired code is no attack: nobody can guess a 256-bit code)
        if (r.Error == "invalid_client")
        {
            limiter.Fail(limitKey);
            if (wait > TimeSpan.Zero)
            {
                ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString();
                return TooMany();
            }
        }
        if (r.Error == "invalid_client" && basic) ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"julos\", charset=\"UTF-8\"";
        return ProtocolError(r.Error!, r.Description!, r.Status);
    }

    // ---- userinfo ----

    private static async Task<IResult> UserInfoAsync(HttpContext ctx)
    {
        if (!Within(ctx, "oidc-userinfo", 120)) return TooMany();
        // the token only in the header Authorization: Bearer (never in the address: it lands in logs)
        var h = ctx.Request.Headers.Authorization.ToString();
        var token = h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;
        var r = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadUserInfo>(), token, ctx.RequestAborted);
        if (!r.Ok)
        {
            if (r.Error!.Code == Unavailable.Code) return NotSetUp();
            ctx.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            return Write(w => w.WriteString("error", "invalid_token"), 401);
        }
        var u = r.Value;
        return Write(w =>
        {
            w.WriteString("sub", u.Sub);
            if (u.Name is not null) { w.WriteString("name", u.Name); w.WriteString("preferred_username", u.Name); }
            IssuerTokens.WriteRoles(w, u.Role, u.Roles);
        });
    }

    // ---- end-session (RP-initiated logout) ----

    private static async Task EndSessionAsync(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var request = ctx.Request;
        if (!Within(ctx, "oidc-end", 60)) { await ProblemAsync(ctx, "too_many"); return; }
        var scope = Scope(ctx);
        var q = request.Query;
        var caller = await CallerAsync(ctx, scope);
        // no cookie arrived: it may have been withheld on the way from the app, so bounce once through a page of ours
        if (caller is null && ShouldBounce(request)) { await GoAsync(ctx, null, Here(request, dropMark: false) + (request.QueryString.HasValue ? "&" : "?") + PageAttribute.BounceMark + "=1"); return; }

        var clientId = One(q, "client_id");
        var look = await scope.Run(ctx.RequestServices.GetRequiredService<ReadSignOut>(), new SignOutQuery(One(q, "id_token_hint"), clientId), ctx.RequestAborted);
        if (!look.Ok) { await ProblemAsync(ctx, "bad_request"); return; }
        var hint = look.Value.Hint;
        // back to the app only with a valid hint of an app that is on and an EXACTLY registered address (else an open redirect)
        var target = IssuerRules.PostLogoutTarget(hint, One(q, "post_logout_redirect_uri"));
        Task Done(Caller? who) => target is not null ? GoAsync(ctx, who, IssuerRules.WithQuery(target, ("state", IssuerRules.OpaqueOk(One(q, "state")) ? One(q, "state") : null)))
            : GoAsync(ctx, who, IssuerPaths.SignedOut + (clientId is null ? "" : "?client_id=" + Uri.EscapeDataString(clientId)));

        if (caller is null) { await Done(null); return; }          // nothing to end

        // Without a question only when the hint fits the session that is ended now (its "sid" is the one THIS session gave THAT app, the person is the same). An old or foreign token of the same person is not enough: then a page asks first.
        var confirmed = hint is not null && await scope.Run(ctx.RequestServices.GetRequiredService<ConfirmSignOutHint>(), hint, ctx.RequestAborted) is { Ok: true, Value: true };
        if (!confirmed)
        {
            var fields = new[] { "id_token_hint", "post_logout_redirect_uri", "state", "client_id" }.Select(n => (n, One(q, n))).Where(f => f.Item2 is not null).Select(f => f.n + "=" + Uri.EscapeDataString(f.Item2!));
            await GoAsync(ctx, caller, IssuerPaths.EndSessionConfirm + (fields.Any() ? "?" + string.Join('&', fields) : ""));
            return;
        }
        var ended = await scope.Run(ctx.RequestServices.GetRequiredService<SignOutThroughApp>(), hint!.App.Name, ctx.RequestAborted);
        if (!ended.Ok) { await ProblemAsync(ctx, "bad_request"); return; }
        ctx.Response.Cookies.Append(Cookies.SessionName(ctx.RequestServices.GetRequiredService<AppId>(), request.IsHttps), "", Cookies.Options(request, TimeSpan.Zero));
        await Done(caller);           // the logout tokens to all apps are delivered by the worker (IssuerLogoutWorker)
    }
}
