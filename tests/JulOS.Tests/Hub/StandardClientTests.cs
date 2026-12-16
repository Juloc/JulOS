using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Tests.Hub;

/// <summary>
/// Decision 124 (docs/OIDC-CLIENTS.md): the sign-in centre as a standard OIDC client library uses it. The client is made through <see cref="StandardClients"/> on the imported made-up install, the tokens are checked the way a stock .NET client checks them
/// (Microsoft's <see cref="JsonWebTokenHandler"/> with keys read from <c>/oidc/jwks</c>), and the doors are driven as a browser and an app drive them. Nobody here is real, every secret is throwaway (SEC-06).
/// </summary>
public class StandardClientTests
{
    private const string Slug = "notes-app", Origin = "https://notes.example.com", Callback = Origin + "/signin-oidc", SignedOut = Origin + "/signed-out", Back = Origin + "/backchannel-logout";
    private const string Scope = "openid profile roles offline_access";
    private static readonly string[] Roles = ["owner", "member", "viewer"];

    private sealed record Std(Guid Id, string Secret);

    /// <summary>Makes a standard client with the declaration of a made-up notes app: three roles, three permissions; the member is a member and the guest a viewer (the owner of the centre holds the first role without a row).</summary>
    private static async Task<Std> MakeAsync(IssuerHost host, string slug = Slug, string alg = IssuerTokens.RsAlg, string origin = Origin, bool declare = true)
    {
        await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
        var made = await StandardClients.UpsertAsync(tx, slug, origin, new StandardPaths("/signin-oidc", "/signed-out", "/backchannel-logout"), name: "Notes " + slug, roles: Roles, alg: alg, at: host.Clock.GetUtcNow());
        Assert.True(made.Ok, made.Error?.Code);
        var id = made.Value.Id;
        if (declare)
        {
            var set = await AppDeclaration.SetAsync(tx, id, Roles, [new("notes.read", ["owner", "member", "viewer"]), new("notes.write", ["owner", "member"]), new("notes.admin", ["owner"])], host.Clock.GetUtcNow(), CancellationToken.None);
            Assert.True(set.Ok, set.Error?.Code);
        }
        Assert.True(await AppRegistry.SetRoleAsync(tx, id, OldInstall.MemberId, "member", CancellationToken.None));
        Assert.True(await AppRegistry.SetRoleAsync(tx, id, OldInstall.GuestId, "viewer", CancellationToken.None));
        await tx.CommitAsync(CancellationToken.None);
        return new Std(id, made.Value.Secret!);
    }

    private sealed record Signed(string IdToken, string AccessToken, string? Refresh, string Scope, JsonElement Body);

    private static async Task<HttpResponseMessage> TokenAsync(IssuerHost host, IEnumerable<(string, string)> fields, string? basic = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oidc/token") { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        if (basic is not null) request.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)));
        return await host.Client.SendAsync(request);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(HttpResponseMessage response)
    {
        using (response) return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<Signed> SignInAsync(IssuerHost host, Std client, string session, string scope = Scope, string slug = Slug)
    {
        var to = await host.VisitAsync(host.AuthorizeUrl(clientId: slug, redirect: Callback, scope: scope), session);
        Assert.StartsWith(Callback + "?", to);
        using var response = await host.TokenAsync(IssuerHost.Query(to)["code"], redirect: Callback, secret: client.Secret, clientId: slug);
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, json);
        var body = JsonDocument.Parse(json).RootElement.Clone();
        return new Signed(body.GetProperty("id_token").GetString()!, body.GetProperty("access_token").GetString()!, body.TryGetProperty("refresh_token", out var r) ? r.GetString() : null, body.GetProperty("scope").GetString()!, body);
    }

    private static Task<HttpResponseMessage> RefreshAsync(IssuerHost host, string? refresh, Std client, string slug = Slug, string? scope = null) =>
        TokenAsync(host, new[] { ("grant_type", "refresh_token"), ("refresh_token", refresh ?? ""), ("client_id", slug), ("client_secret", client.Secret) }.Concat(scope is null ? [] : [("scope", scope)]));

    /// <summary>What a stock .NET client does: the signature against the keys of the key set the centre publishes, the issuer, the audience (the client id), the lifetime, and only the algorithm it expects.</summary>
    private static async Task<JsonWebToken> VerifyAsync(IssuerHost host, string token, string alg, string slug = Slug)
    {
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = OldInstall.IssuerAddress, ValidAudience = slug, IssuerSigningKeys = (await host.JwksAsync()).GetSigningKeys(), ValidAlgorithms = [alg], ValidateLifetime = true,
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        return (JsonWebToken)result.SecurityToken;
    }

    private static string[] Strings(JsonWebToken t, string name) => t.GetPayloadValue<string[]>(name);

    // ---- discovery and keys ----

    [Fact]
    public async Task The_discovery_document_says_what_a_stock_client_reads_and_answers_at_both_spellings_of_the_path()
    {
        await using var host = await IssuerHost.StartAsync();
        using var plain = JsonDocument.Parse(await host.Client.GetStringAsync("/.well-known/openid-configuration"));
        var d = plain.RootElement;
        Assert.Equal(OldInstall.IssuerAddress, d.GetProperty("issuer").GetString());          // no trailing slash
        Assert.Equal(["openid", "profile", "email", "roles", "offline_access"], d.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["S256"], d.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["authorization_code", "refresh_token"], d.GetProperty("grant_types_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(OldInstall.IssuerAddress + "/oidc/end-session", d.GetProperty("end_session_endpoint").GetString());
        Assert.True(d.GetProperty("backchannel_logout_supported").GetBoolean());
        Assert.True(d.GetProperty("backchannel_logout_session_supported").GetBoolean());
        Assert.Contains("client_secret_post", d.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("client_secret_basic", d.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["ES256"], d.GetProperty("id_token_signing_alg_values_supported").EnumerateArray().Select(e => e.GetString()));          // only what is used: no client wants RS256 yet

        await MakeAsync(host);
        using var again = JsonDocument.Parse(await host.Client.GetStringAsync("/.well-known/openid-configuration/"));
        Assert.Equal(["ES256", "RS256"], again.RootElement.GetProperty("id_token_signing_alg_values_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(OldInstall.IssuerAddress, again.RootElement.GetProperty("issuer").GetString());
    }

    [Fact]
    public async Task The_key_set_lists_the_RSA_key_with_kid_and_alg_only_when_a_client_uses_it_and_the_EC_key_stays()
    {
        await using var host = await IssuerHost.StartAsync();
        using (var before = JsonDocument.Parse(await host.Client.GetStringAsync("/oidc/jwks")))
            Assert.DoesNotContain(before.RootElement.GetProperty("keys").EnumerateArray(), k => k.GetProperty("kty").GetString() == "RSA");
        await MakeAsync(host);
        using var after = JsonDocument.Parse(await host.Client.GetStringAsync("/oidc/jwks"));
        var keys = after.RootElement.GetProperty("keys").EnumerateArray().ToList();
        var rsa = Assert.Single(keys, k => k.GetProperty("kty").GetString() == "RSA");
        Assert.Equal("RS256", rsa.GetProperty("alg").GetString());
        Assert.Equal("sig", rsa.GetProperty("use").GetString());
        Assert.False(string.IsNullOrEmpty(rsa.GetProperty("kid").GetString()));
        Assert.Equal(2048, Base64UrlEncoder.DecodeBytes(rsa.GetProperty("n").GetString()!).Length * 8);
        Assert.Contains(keys, k => k.GetProperty("kty").GetString() == "EC" && k.GetProperty("kid").GetString() == OldInstall.ActiveKid);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where alg = 'RS256' and retired_at is null"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where alg = 'ES256' and retired_at is null"));
    }

    // ---- the client ----

    [Fact]
    public async Task A_standard_client_is_made_with_its_addresses_one_secret_and_RS256_and_a_base_app_stays_as_it_was()
    {
        await using var host = await IssuerHost.StartAsync();
        await using (var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None))
        {
            var made = await StandardClients.UpsertAsync(tx, "wiki", "https://wiki.example.com/", new StandardPaths("/cb", "/bye"), at: host.Clock.GetUtcNow());
            Assert.True(made.Ok, made.Error?.Code);
            Assert.True(made.Value.Created);
            Assert.False(string.IsNullOrEmpty(made.Value.Secret));
            await tx.CommitAsync(CancellationToken.None);
        }
        Assert.Equal("https://wiki.example.com/cb", await host.Data.ScalarAsync<string>("select redirect_uris[1] from oidc_apps where client_id = 'wiki'", CancellationToken.None));
        Assert.Equal("https://wiki.example.com/bye", await host.Data.ScalarAsync<string>("select post_logout_uris[1] from oidc_apps where client_id = 'wiki'", CancellationToken.None));
        Assert.Equal("RS256|standard|{admin,user}", await host.Data.ScalarAsync<string>("select id_token_signed_response_alg || '|' || kind || '|' || roles::text from oidc_apps where client_id = 'wiki'", CancellationToken.None));
        Assert.Null(await host.Data.ScalarAsync<string>("select backchannel_uri from oidc_apps where client_id = 'wiki'", CancellationToken.None));
        Assert.Equal("ES256|base", await host.Data.ScalarAsync<string>("select id_token_signed_response_alg || '|' || kind from oidc_apps where client_id = $1", CancellationToken.None, OldInstall.AppClientId));
    }

    [Fact]
    public async Task The_slug_the_origin_and_the_paths_are_checked_and_a_second_call_keeps_the_secret_unless_asked()
    {
        await using var host = await IssuerHost.StartAsync();
        await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
        var paths = new StandardPaths("/cb", "/bye", "/bc");
        async Task<string?> CodeAsync(string slug, string origin, StandardPaths? p = null, string alg = "RS256") => (await StandardClients.UpsertAsync(tx, slug, origin, p ?? paths, alg: alg, at: host.Clock.GetUtcNow())).Error?.Code;

        Assert.Equal("hub.slug", await CodeAsync("A", "https://a.example.com"));
        Assert.Equal("hub.slug", await CodeAsync("a", "https://a.example.com"));                          // two characters at least
        Assert.Equal("hub.slug", await CodeAsync("-ab", "https://a.example.com"));
        Assert.Equal("hub.slug", await CodeAsync("ab_c", "https://a.example.com"));
        Assert.Equal("hub.slug", await CodeAsync(new string('a', 41), "https://a.example.com"));
        Assert.Equal("hub.slug", await CodeAsync("0123456789abcdef0123456789abcdef", "https://a.example.com"));          // the shape of a made client id
        Assert.Equal("hub.origin", await CodeAsync("ab", "https://a.example.com/path"));
        Assert.Equal("hub.origin", await CodeAsync("ab", "https://a.example.com?x=1"));
        Assert.Equal("hub.origin", await CodeAsync("ab", "http://a.example.com"));                         // https, or http to localhost
        Assert.Equal("hub.path", await CodeAsync("ab", "https://a.example.com", new StandardPaths("cb", "/bye")));
        Assert.Equal("hub.path", await CodeAsync("ab", "https://a.example.com", new StandardPaths("/cb?x=1", "/bye")));
        Assert.Equal("hub.alg", await CodeAsync("ab", "https://a.example.com", alg: "none"));
        Assert.Equal("hub.slug", await CodeAsync(OldInstall.AppClientId, "https://a.example.com"));        // the client id of a base app has the shape of a made one
        await tx.ExecAsync("insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles) values ('Legacy', 'legacy-app', 'seed-filler-hash', array['https://legacy.example.com/cb'], array['user'])", CancellationToken.None);
        Assert.Equal("hub.slug_taken", await CodeAsync("legacy-app", "https://a.example.com"));            // an app of the family that has a slug as client id is never taken over
        Assert.Equal("hub.address", await CodeAsync("ab", "https://127.0.0.1", new StandardPaths("/cb", "/bye", "/bc")));                  // a back-channel address on the centre's own machine is never allowed

        var first = await StandardClients.UpsertAsync(tx, "ab", "https://a.example.com", paths, at: host.Clock.GetUtcNow());
        Assert.True(first.Ok, first.Error?.Code);
        Assert.NotNull(first.Value.Secret);
        var second = await StandardClients.UpsertAsync(tx, "ab", "https://b.example.com", paths, at: host.Clock.GetUtcNow());
        Assert.True(second.Ok, second.Error?.Code);
        Assert.Null(second.Value.Secret);                                                                    // the secret stays
        Assert.Equal(first.Value.Id, second.Value.Id);
        Assert.Equal("https://b.example.com/cb", (await tx.QueryAsync("select redirect_uris[1] from oidc_apps where client_id = 'ab'", r => r.GetString(0), CancellationToken.None))[0]);
        var rotated = await StandardClients.UpsertAsync(tx, "ab", "https://b.example.com", paths, rotateSecret: true, at: host.Clock.GetUtcNow());
        Assert.NotNull(rotated.Value.Secret);
        Assert.NotEqual(first.Value.Secret, rotated.Value.Secret);

        Assert.True(await StandardClients.RemoveAsync(tx, "ab"));
        Assert.False(await StandardClients.RemoveAsync(tx, "ab"));
        Assert.False(await StandardClients.RemoveAsync(tx, "legacy-app"));                                    // a base app is not removed here
    }

    // ---- PKCE, the secret, the address ----

    [Fact]
    public async Task PKCE_is_required_and_checked_a_missing_or_plain_challenge_is_refused_and_a_wrong_verifier_burns_the_code()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var session = await host.SessionOfAsync(OldInstall.MemberId);

        async Task<Dictionary<string, string>> AuthorizeAsync(string url) => IssuerHost.Query(await host.VisitAsync(url, session));
        var none = $"/oidc/authorize?client_id={Slug}&redirect_uri={Uri.EscapeDataString(Callback)}&response_type=code&scope={Uri.EscapeDataString(Scope)}&state=s1&nonce=n1";
        Assert.Equal("invalid_request", (await AuthorizeAsync(none))["error"]);                                                    // no challenge at all
        Assert.Equal("invalid_request", (await AuthorizeAsync(none + "&code_challenge=" + IssuerHost.Challenge + "&code_challenge_method=plain"))["error"]);
        Assert.Equal("invalid_request", (await AuthorizeAsync(none + "&code_challenge=" + IssuerHost.Verifier))["error"]);          // a verifier as challenge, without a method
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_codes"));

        var to = await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session);
        var code = IssuerHost.Query(to)["code"];
        var (status, body) = await ReadAsync(await host.TokenAsync(code, verifier: new string('x', 50), redirect: Callback, secret: client.Secret, clientId: Slug));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());
        var (again, _) = await ReadAsync(await host.TokenAsync(code, redirect: Callback, secret: client.Secret, clientId: Slug));          // now with the right verifier: the code is used up
        Assert.Equal(HttpStatusCode.BadRequest, again);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_tokens"));
        // no verifier at all is refused too
        var third = IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session))["code"];
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(await host.TokenAsync(third, verifier: null, redirect: Callback, secret: client.Secret, clientId: Slug))).Status);
    }

    [Fact]
    public async Task A_wrong_client_secret_is_refused_for_both_ways_of_logging_in_and_the_right_one_works_in_both()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        async Task<string> CodeAsync() => IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session))["code"];

        var (post, postBody) = await ReadAsync(await host.TokenAsync(await CodeAsync(), redirect: Callback, secret: "wrong-secret", clientId: Slug));
        Assert.Equal(HttpStatusCode.Unauthorized, post);
        Assert.Equal("invalid_client", postBody.GetProperty("error").GetString());
        using var basicWrong = await host.TokenAsync(await CodeAsync(), redirect: Callback, secret: "wrong-secret", clientId: Slug, basic: true);
        Assert.Equal(HttpStatusCode.Unauthorized, basicWrong.StatusCode);
        Assert.Contains("Basic", basicWrong.Headers.WwwAuthenticate.ToString());
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_tokens"));

        using var basicRight = await host.TokenAsync(await CodeAsync(), redirect: Callback, secret: client.Secret, clientId: Slug, basic: true);
        Assert.Equal(HttpStatusCode.OK, basicRight.StatusCode);
        using var postRight = await host.TokenAsync(await CodeAsync(), redirect: Callback, secret: client.Secret, clientId: Slug);
        Assert.Equal(HttpStatusCode.OK, postRight.StatusCode);
    }

    [Fact]
    public async Task The_return_address_must_be_the_registered_one_exactly_at_authorize_and_again_at_the_exchange()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        foreach (var wrong in new[] { Callback + "/", Callback + "?x=1", "https://notes.example.com/other", "http://notes.example.com/signin-oidc", "https://NOTES.example.com/signin-oidc", "https://evil.example.com/signin-oidc" })
            Assert.StartsWith("/oidc/problem", await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: wrong, scope: Scope), session));          // an error page, never a redirect to the unregistered address

        var code = IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session))["code"];
        var (status, body) = await ReadAsync(await host.TokenAsync(code, redirect: Origin + "/elsewhere", secret: client.Secret, clientId: Slug));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());
    }

    // ---- the tokens ----

    [Fact]
    public async Task The_role_claims_come_only_with_the_scope_roles_and_are_right_for_every_role_in_the_id_token_the_access_token_and_userinfo()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var people = new (Guid Id, string Role, string[] Entitlements)[]
        {
            (OldInstall.OwnerId, "owner", ["notes.admin", "notes.read", "notes.write"]),          // the owner of the centre holds the first role, not "admin"
            (OldInstall.MemberId, "member", ["notes.read", "notes.write"]),
            (OldInstall.GuestId, "viewer", ["notes.read"]),
        };
        foreach (var (id, role, entitlements) in people)
        {
            var session = await host.SessionOfAsync(id);
            var withRoles = await SignInAsync(host, client, session, "openid profile roles");
            var idToken = await VerifyAsync(host, withRoles.IdToken, "RS256");
            var access = await VerifyAsync(host, withRoles.AccessToken, "RS256");
            foreach (var t in new[] { idToken, access })
            {
                Assert.Equal(role, IssuerTokens.Claim(t, "role"));
                Assert.Equal(entitlements, Strings(t, "entitlements"));
                Assert.True(t.TryGetPayloadValue<JsonElement>("mat_quotas", out var quotas));
                Assert.Equal(JsonValueKind.Object, quotas.ValueKind);
                Assert.Empty(quotas.EnumerateObject());                                                // no quotas exist yet
                Assert.False(t.TryGetPayloadValue<object>("groups", out _));
            }
            using var info = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
            info.Headers.Add("Authorization", "Bearer " + withRoles.AccessToken);
            var (status, body) = await ReadAsync(await host.Client.SendAsync(info));
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(role, body.GetProperty("role").GetString());
            Assert.Equal(entitlements, body.GetProperty("entitlements").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(JsonValueKind.Object, body.GetProperty("mat_quotas").ValueKind);

            // without the scope there is no role, no entitlements and no quotas anywhere
            var without = await SignInAsync(host, client, session, "openid profile");
            foreach (var t in new[] { await VerifyAsync(host, without.IdToken, "RS256"), await VerifyAsync(host, without.AccessToken, "RS256") })
                foreach (var claim in new[] { "role", "entitlements", "mat_quotas" }) Assert.False(t.TryGetPayloadValue<object>(claim, out _), claim);
            using var plainInfo = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
            plainInfo.Headers.Add("Authorization", "Bearer " + without.AccessToken);
            var (_, plain) = await ReadAsync(await host.Client.SendAsync(plainInfo));
            Assert.False(plain.TryGetProperty("role", out _));
            Assert.False(plain.TryGetProperty("entitlements", out _));
            Assert.Equal(idToken.Subject, plain.GetProperty("sub").GetString());
        }
    }

    [Fact]
    public async Task The_access_token_is_a_JWT_for_the_client_that_verifies_with_the_key_set_and_carries_the_standard_claims()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var access = await VerifyAsync(host, tokens.AccessToken, "RS256");
        Assert.Equal("at+jwt", access.Typ);
        Assert.Equal(Slug, Assert.Single(access.Audiences));
        Assert.Equal(OldInstall.MemberSub.ToString(), access.Subject);
        Assert.Equal(Scope, IssuerTokens.Claim(access, "scope"));
        Assert.Equal(OldInstall.IssuerAddress, access.Issuer);
        Assert.False(string.IsNullOrEmpty(IssuerTokens.Claim(access, "jti")));
        Assert.Equal(300, access.GetPayloadValue<long>("exp") - access.GetPayloadValue<long>("iat"));
        Assert.Equal(300, tokens.Body.GetProperty("expires_in").GetInt32());
        Assert.Equal("Bearer", tokens.Body.GetProperty("token_type").GetString());
        // the key is the one the key set names
        var rsaKid = await host.Data.ScalarAsync<string>("select kid from oidc_keys where alg = 'RS256' and retired_at is null", CancellationToken.None);
        Assert.Equal(rsaKid, access.Kid);

        // a token of another client, or one with another algorithm, does not pass the check of an app
        await Assert.ThrowsAsync<Xunit.Sdk.TrueException>(async () => await VerifyAsync(host, tokens.AccessToken, "ES256"));
        await Assert.ThrowsAsync<Xunit.Sdk.TrueException>(async () => await VerifyAsync(host, tokens.AccessToken, "RS256", slug: "other-app"));
    }

    [Fact]
    public async Task ES256_and_RS256_clients_both_verify_through_the_key_set_each_with_its_own_key()
    {
        await using var host = await IssuerHost.StartAsync();
        var rs = await MakeAsync(host);
        var es = await MakeAsync(host, slug: "notes-ec", alg: IssuerTokens.Alg, origin: "https://ec.example.com");
        async Task<(string IdToken, string AccessToken)> InAsync(Std client, string slug, string origin)
        {
            var to = await host.VisitAsync(host.AuthorizeUrl(clientId: slug, redirect: origin + "/signin-oidc", scope: Scope), await host.SessionOfAsync(OldInstall.MemberId));
            using var response = await host.TokenAsync(IssuerHost.Query(to)["code"], redirect: origin + "/signin-oidc", secret: client.Secret, clientId: slug);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            return (body.GetProperty("id_token").GetString()!, body.GetProperty("access_token").GetString()!);
        }
        var a = await InAsync(rs, Slug, Origin);
        var b = await InAsync(es, "notes-ec", "https://ec.example.com");
        Assert.Equal("RS256", (await VerifyAsync(host, a.IdToken, "RS256")).Alg);
        Assert.Equal("RS256", (await VerifyAsync(host, a.AccessToken, "RS256")).Alg);
        Assert.Equal("ES256", (await VerifyAsync(host, b.IdToken, "ES256", "notes-ec")).Alg);
        Assert.Equal("ES256", (await VerifyAsync(host, b.AccessToken, "ES256", "notes-ec")).Alg);
        Assert.NotEqual((await VerifyAsync(host, a.IdToken, "RS256")).Kid, (await VerifyAsync(host, b.IdToken, "ES256", "notes-ec")).Kid);
    }

    [Fact]
    public async Task A_base_app_is_read_as_it_was_ES256_role_always_an_opaque_access_token_and_no_refresh_token_even_when_asked()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var to = await host.VisitAsync(host.AuthorizeUrl(scope: Scope), session);
        using var response = await host.TokenAsync(IssuerHost.Query(to)["code"]);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.False(body.TryGetProperty("refresh_token", out _));
        Assert.Equal("openid profile", body.GetProperty("scope").GetString());                          // roles and offline_access are passed over
        var id = await host.VerifyAsync(body.GetProperty("id_token").GetString()!);
        Assert.Equal("editor", IssuerTokens.Claim(id, "role"));
        Assert.False(id.TryGetPayloadValue<object>("entitlements", out _));
        Assert.DoesNotContain('.', body.GetProperty("access_token").GetString()!);                      // opaque
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        using var refresh = await TokenAsync(host, [("grant_type", "refresh_token"), ("refresh_token", "x"), ("client_id", OldInstall.AppClientId), ("client_secret", OldInstall.AppSecret)]);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
    }

    // ---- access ----

    [Fact]
    public async Task A_person_without_a_role_in_the_app_gets_the_no_access_page_and_no_code_and_a_lost_role_stops_the_exchange()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var stranger = await host.Kit.AddPersonAsync("stranger", "admin");          // an administrator of JulOS, but no role in the app
        Assert.StartsWith("/oidc/no-access", await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), stranger.Token));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_codes"));
        var silent = IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope, extra: "&prompt=none"), stranger.Token));
        Assert.Equal("access_denied", silent["error"]);

        // a code that was issued, and the role goes before the exchange: refused
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var code = IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session))["code"];
        await host.Data.ExecAsync("delete from oidc_roles where app_id = $1 and user_id = $2", CancellationToken.None, client.Id, OldInstall.MemberId);
        var (status, body) = await ReadAsync(await host.TokenAsync(code, redirect: Callback, secret: client.Secret, clientId: Slug));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());
    }

    // ---- refresh tokens ----

    [Fact]
    public async Task A_refresh_token_is_stored_as_a_hash_rotated_at_every_use_and_a_dead_one_that_comes_back_ends_the_whole_family()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var first = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        Assert.NotNull(first.Refresh);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh where hash = $1", first.Refresh!));          // never in the clear
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_refresh where hash = $1", IssuerRules.Hash(first.Refresh!)));

        var (s1, b1) = await ReadAsync(await RefreshAsync(host, first.Refresh, client));
        Assert.Equal(HttpStatusCode.OK, s1);
        var second = b1.GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(first.Refresh, second);
        var newAccess = await VerifyAsync(host, b1.GetProperty("access_token").GetString()!, "RS256");
        Assert.Equal(Slug, Assert.Single(newAccess.Audiences));
        Assert.Equal("member", IssuerTokens.Claim(newAccess, "role"));
        var newId = await VerifyAsync(host, b1.GetProperty("id_token").GetString()!, "RS256");
        Assert.Equal(IssuerTokens.Claim(await VerifyAsync(host, first.IdToken, "RS256"), "sid"), IssuerTokens.Claim(newId, "sid"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_refresh where used_at is null"));          // one live token in the family

        var (s2, b2) = await ReadAsync(await RefreshAsync(host, second, client));
        Assert.Equal(HttpStatusCode.OK, s2);
        var third = b2.GetProperty("refresh_token").GetString()!;

        // the first one comes back: the family is over, the live token with it
        var (reuse, reuseBody) = await ReadAsync(await RefreshAsync(host, first.Refresh, client));
        Assert.Equal(HttpStatusCode.BadRequest, reuse);
        Assert.Equal("invalid_grant", reuseBody.GetProperty("error").GetString());
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(await RefreshAsync(host, third, client))).Status);
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.refresh_reused'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where reason = 'refresh_reused'"));          // and the app hears that the session ends
    }

    [Fact]
    public async Task A_refresh_needs_the_clients_secret_and_the_scope_can_only_get_narrower()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var (wrong, body) = await ReadAsync(await RefreshAsync(host, tokens.Refresh, new Std(client.Id, "wrong-secret")));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong);
        Assert.Equal("invalid_client", body.GetProperty("error").GetString());
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_refresh where used_at is null"));          // a wrong login does not touch the token

        var (wider, widerBody) = await ReadAsync(await RefreshAsync(host, tokens.Refresh, client, scope: "openid email admin"));
        Assert.Equal("invalid_scope", widerBody.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, wider);

        var (ok, narrow) = await ReadAsync(await RefreshAsync(host, tokens.Refresh, client, scope: "openid"));
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal("openid", narrow.GetProperty("scope").GetString());
        var access = await VerifyAsync(host, narrow.GetProperty("access_token").GetString()!, "RS256");
        Assert.False(access.TryGetPayloadValue<object>("role", out _));                                    // no roles scope, no role claims

        // a refresh token of another client is nothing for this one
        var other = await MakeAsync(host, slug: "other-app", origin: "https://other.example.com");
        var (cross, _) = await ReadAsync(await RefreshAsync(host, narrow.GetProperty("refresh_token").GetString(), other, slug: "other-app"));
        Assert.Equal(HttpStatusCode.BadRequest, cross);
    }

    [Fact]
    public async Task A_refresh_is_refused_and_the_family_goes_when_the_person_loses_the_role_in_the_app_through_the_real_page_and_the_app_hears_of_it_signed_with_RS256()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await SignInAsync(host, client, session);
        var sid = IssuerTokens.Claim(await VerifyAsync(host, tokens.IdToken, "RS256"), "sid");

        var owner = new OwnerPages(host, await host.SessionOfAsync(OldInstall.OwnerId));
        var removed = await owner.PostAsync($"/centre/apps/{client.Id}/roles/{OldInstall.MemberId}", ("role", ""));
        Assert.Equal(HttpStatusCode.SeeOther, removed.Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));                      // revoked in the same step that queues the logout

        var (status, body) = await ReadAsync(await RefreshAsync(host, tokens.Refresh, client));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());
        Assert.StartsWith("/oidc/no-access", await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session));

        // the back-channel logout goes to the client's address with sub and sid, signed with its algorithm
        Assert.Equal(1, await host.DeliverAsync());
        var (url, logout) = Assert.Single(host.Posted);
        Assert.Equal(Back, url.ToString());
        var jwt = await VerifyAsync(host, logout, "RS256");
        Assert.Equal("logout+jwt", jwt.Typ);
        Assert.Equal(sid, IssuerTokens.Claim(jwt, "sid"));
        Assert.Equal(OldInstall.MemberSub.ToString(), jwt.Subject);
        Assert.True(jwt.TryGetPayloadValue<object>("events", out _));
        Assert.False(jwt.TryGetPayloadValue<object>("nonce", out _));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where reason = 'role_removed' and done_at is not null"));
    }

    [Fact]
    public async Task A_role_that_changes_ends_the_refresh_tokens_and_the_session_of_the_app_too()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var owner = new OwnerPages(host, await host.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.SeeOther, (await owner.PostAsync($"/centre/apps/{client.Id}/roles/{OldInstall.MemberId}", ("role", "viewer"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(await RefreshAsync(host, tokens.Refresh, client))).Status);
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Single(host.Posted);
    }

    [Fact]
    public async Task A_refresh_is_refused_when_the_client_is_disabled_and_after_it_is_enabled_again_the_old_token_is_gone()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var owner = new OwnerPages(host, await host.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.SeeOther, (await owner.PostAsync($"/centre/apps/{client.Id}/block")).Status);
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await RefusedAsync(host, tokens.Refresh, client));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        await owner.PostAsync($"/centre/apps/{client.Id}/unblock");
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await RefusedAsync(host, tokens.Refresh, client));
    }

    [Fact]
    public async Task A_refresh_is_refused_after_the_client_secret_is_changed_and_after_the_client_is_deleted()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var owner = new OwnerPages(host, await host.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/centre/apps/{client.Id}/secret")).Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await RefusedAsync(host, tokens.Refresh, client));         // the old secret is dead

        var second = await SignInAfterNewSecretAsync(host, client);
        await owner.PostAsync($"/centre/apps/{client.Id}/block");
        Assert.Equal(HttpStatusCode.SeeOther, (await owner.PostAsync($"/centre/apps/{client.Id}/delete")).Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), await RefusedAsync(host, second, client));
    }

    private static async Task<string> SignInAfterNewSecretAsync(IssuerHost host, Std old)
    {
        // the new secret is shown only on the page; put a known throwaway one in its place for the next sign-in
        await host.Data.ExecAsync("update oidc_apps set secret_hash = $2 where id = $1", CancellationToken.None, old.Id, IssuerRules.Hash("second-secret-throwaway"));
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var to = await host.VisitAsync(host.AuthorizeUrl(clientId: Slug, redirect: Callback, scope: Scope), session);
        using var response = await host.TokenAsync(IssuerHost.Query(to)["code"], redirect: Callback, secret: "second-secret-throwaway", clientId: Slug);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("refresh_token").GetString()!;
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(IssuerHost host, string? refresh, Std client)
    {
        var (status, body) = await ReadAsync(await RefreshAsync(host, refresh, client));
        return (status, body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_sign_out_ends_the_refresh_tokens_and_a_session_that_ends_in_any_way_does_too()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await SignInAsync(host, client, session);
        var other = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.GuestId));
        // the app signs the person out through the end-session endpoint with its hint
        using var response = await host.GetAsync($"/oidc/end-session?id_token_hint={Uri.EscapeDataString(tokens.IdToken)}&client_id={Slug}&post_logout_redirect_uri={Uri.EscapeDataString(SignedOut)}&state=bye", session);
        Assert.Equal(SignedOut + "?state=bye", IssuerHost.Target(await response.Content.ReadAsStringAsync()));
        await host.DeliverAsync();                                                                          // the worker's round removes what hangs on a session that is gone
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await RefusedAsync(host, tokens.Refresh, client));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_refresh"));                      // the other person's token stays
        Assert.Single(host.Posted, p => p.Url.ToString() == Back);

        await host.Data.ExecAsync("delete from sessions where user_id = $1", CancellationToken.None, OldInstall.GuestId);          // a device removed, an expiry, a blocked person
        await host.DeliverAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await RefusedAsync(host, other.Refresh, client));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
    }

    [Fact]
    public async Task The_signed_access_token_opens_userinfo_until_its_family_is_revoked_and_a_forged_one_does_not()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        async Task<HttpStatusCode> InfoAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
            request.Headers.Add("Authorization", "Bearer " + token);
            using var response = await host.Client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await InfoAsync(tokens.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync(tokens.IdToken));                         // an ID token is no access token
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync(tokens.AccessToken[..^3] + "AAA"));        // a changed signature
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync("a.b.c"));

        var refreshed = await ReadAsync(await RefreshAsync(host, tokens.Refresh, client));
        var access = refreshed.Body.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await InfoAsync(access));
        await RefreshAsync(host, tokens.Refresh, client);                                                   // the dead token again: the family and what it signed go
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync(access));

        // a token signed by an unknown key is refused (a key made on the spot)
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var forged = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = OldInstall.IssuerAddress, Audience = Slug, Subject = new System.Security.Claims.ClaimsIdentity([new("sub", OldInstall.MemberSub.ToString()), new("jti", "x")]), Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa), "RS256"), TokenType = "at+jwt",
        });
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync(forged));
    }

    [Fact]
    public async Task The_reuse_of_a_dead_refresh_token_also_stops_the_first_access_token_from_the_exchange_of_the_code()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var first = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        async Task<HttpStatusCode> InfoAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
            request.Headers.Add("Authorization", "Bearer " + token);
            using var response = await host.Client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await InfoAsync(first.AccessToken));
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(await RefreshAsync(host, first.Refresh, client))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(await RefreshAsync(host, first.Refresh, client))).Status);          // the dead token comes back
        Assert.Equal(HttpStatusCode.Unauthorized, await InfoAsync(first.AccessToken));                                                // the first access token goes with the family
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_tokens"));
    }

    [Fact]
    public async Task A_refresh_after_the_session_expired_is_refused_and_the_client_still_hears_of_the_sign_out()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync($"update sessions set last_seen = now() - interval '{Base.Accounts.SessionStore.IdleDays + 1} days' where user_id = $1", CancellationToken.None, OldInstall.MemberId);          // idle expiry
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await RefusedAsync(host, tokens.Refresh, client));          // refused before the worker's sweep has run
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal(1, await host.DeliverAsync());                                                                            // the sweep queues the logout of the still known grant
        Assert.Single(host.Posted, p => p.Url.ToString() == Back);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where reason = 'session_ended' and done_at is not null"));
    }

    [Fact]
    public async Task Another_signing_algorithm_for_a_client_ends_its_refresh_tokens_and_access_tokens_so_people_sign_in_again()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        async Task<IReadOnlyList<(string, bool)>> UpsertAsync(string alg)
        {
            await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
            var made = await StandardClients.UpsertAsync(tx, Slug, Origin, new StandardPaths("/signin-oidc", "/signed-out", "/backchannel-logout"), name: "Notes " + Slug, alg: alg, at: host.Clock.GetUtcNow());
            Assert.True(made.Ok, made.Error?.Code);
            await tx.CommitAsync(CancellationToken.None);
            return [];
        }
        await UpsertAsync(IssuerTokens.RsAlg);                                                                                 // the same algorithm: nothing ends
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_tokens"));

        await UpsertAsync(IssuerTokens.Alg);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_tokens"));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), await RefusedAsync(host, tokens.Refresh, client));
        Assert.Equal(1, await host.DeliverAsync());                                                                            // the client hears that the session ends
        var again = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        Assert.Equal("ES256", (await VerifyAsync(host, again.IdToken, "ES256")).Alg);
    }

    [Fact]
    public async Task A_rotation_of_the_signing_key_renews_both_keys_and_the_old_ones_stay_in_the_key_set_for_a_while()
    {
        await using var host = await IssuerHost.StartAsync();
        var client = await MakeAsync(host);
        var tokens = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        var oldRsa = (await VerifyAsync(host, tokens.IdToken, "RS256")).Kid;
        var owner = new OwnerPages(host, await host.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.SeeOther, (await owner.PostAsync("/centre/keys/rotate")).Status);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where alg = 'RS256' and retired_at is null"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where alg = 'RS256' and retired_at is not null"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where alg = 'ES256' and retired_at is null and kid <> $1", OldInstall.ActiveKid));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_keys where retired_at is not null and private_sealed is not null"));          // a retired key can sign no more

        // the old token still checks (the old key stays in the key set), and a new sign-in is signed by the new key
        await VerifyAsync(host, tokens.IdToken, "RS256");
        var fresh = await SignInAsync(host, client, await host.SessionOfAsync(OldInstall.MemberId));
        Assert.NotEqual(oldRsa, (await VerifyAsync(host, fresh.IdToken, "RS256")).Kid);
    }

    /// <summary>The owner's pages as a browser posts them, with the press of "Really?" for a dangerous step (the same as the centre's own tests).</summary>
    private sealed class OwnerPages(IssuerHost host, string session)
    {
        public async Task<(HttpStatusCode Status, string Html)> PostAsync(string path, params (string, string)[] fields)
        {
            var answer = await SendAsync(path, fields);
            if (!ReallyKit.IsReally(answer.Status, answer.Html)) return answer;
            var (action, question) = ReallyKit.Question(answer.Html);
            return await SendAsync(action, question);
        }

        private async Task<(HttpStatusCode Status, string Html)> SendAsync(string path, (string, string)[] fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            request.Headers.Add("Accept-Language", "en");
            using var response = await host.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }
}
