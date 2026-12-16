using JulOS.Hub;

namespace JulOS.Tests.Hub;

/// <summary>The pure rules of the sign-in centre (no database): PKCE after the example of the RFC, addresses, scopes, secrets (moved from the old OidcRulesTests).</summary>
public sealed class IssuerRulesTests
{
    [Fact]
    public void Pkce_matches_the_example_of_RFC_7636_and_rejects_anything_else()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk", challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.Equal(challenge, IssuerRules.S256(verifier));
        Assert.True(IssuerRules.VerifierMatches(verifier, challenge));
        Assert.False(IssuerRules.VerifierMatches(verifier + "x", challenge));
        Assert.False(IssuerRules.VerifierMatches("kurz", IssuerRules.S256("kurz")));                          // too short: not a valid verifier
        Assert.False(IssuerRules.VerifierMatches(null, challenge));
        Assert.False(IssuerRules.VerifierMatches(new string('a', 129), challenge));
        Assert.True(IssuerRules.ChallengeOk(challenge));
        Assert.False(IssuerRules.ChallengeOk("plain-text"));
        Assert.False(IssuerRules.ChallengeOk(null));
    }

    [Theory]
    [InlineData("https://app.example/cb", true)]
    [InlineData("https://app.example:8443/a/b?x=1", true)]
    [InlineData("http://localhost:5000/cb", true)]
    [InlineData("http://127.0.0.1/cb", true)]
    [InlineData("http://[::1]:5000/cb", true)]
    [InlineData("http://dev.localhost/cb", true)]
    [InlineData("http://app.example/cb", false)]                  // http only to localhost
    [InlineData("http://localhost.evil.example/cb", false)]
    [InlineData("https://*.example/cb", false)]                   // no wildcards
    [InlineData("https://app.example/cb#x", false)]               // no fragment
    [InlineData("https://u:p@app.example/cb", false)]             // no user and password
    [InlineData("//app.example/cb", false)]
    [InlineData("/cb", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,x", false)]
    [InlineData("https://app.example/c b", false)]
    [InlineData("https://app.example/cb\r\nX: y", false)]
    [InlineData("", false)]
    public void Registered_addresses_are_absolute_https_without_wildcards_fragments_or_credentials(string uri, bool ok) =>
        Assert.Equal(ok, IssuerRules.UriProblem(uri) is null);

    [Fact]
    public void Scopes_need_openid_and_unknown_ones_are_dropped_not_granted()
    {
        Assert.Equal(["openid"], IssuerRules.GrantedScopes("openid")!);
        Assert.Equal(["openid", "profile"], IssuerRules.GrantedScopes("profile openid")!.Order());
        Assert.Equal(["openid"], IssuerRules.GrantedScopes("openid offline_access admin")!);         // there is no offline_access and there are no scopes of its own
        Assert.Equal(["openid", "profile", "email", "roles", "offline_access"], IssuerRules.GrantedScopes("openid profile email roles offline_access admin", standard: true)!);          // a standard client (decision 124)
        Assert.Null(IssuerRules.GrantedScopes("profile"));
        Assert.Null(IssuerRules.GrantedScopes(null));
        Assert.Null(IssuerRules.GrantedScopes(new string('a', 600)));
    }

    [Fact]
    public void Secrets_are_long_random_and_compared_by_hash()
    {
        var a = IssuerRules.NewSecret(); var b = IssuerRules.NewSecret();
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 43);
        var hash = IssuerRules.Hash(a);
        Assert.Matches("^[a-f0-9]{64}$", hash);
        Assert.True(IssuerRules.SecretMatches(a, hash));
        Assert.False(IssuerRules.SecretMatches(b, hash));
        Assert.False(IssuerRules.SecretMatches(null, hash));
        Assert.False(IssuerRules.SecretMatches(a, "kurz"));
        Assert.True(IssuerRules.LooksLikeClientId(IssuerRules.NewClientId()));
        Assert.False(IssuerRules.LooksLikeClientId("x' or '1'='1"));
    }

    [Fact]
    public void The_return_address_gets_its_fields_encoded_and_keeps_a_query_it_already_has()
    {
        Assert.Equal("https://a.example/cb?code=c&state=a%20b%26c", IssuerRules.WithQuery("https://a.example/cb", ("code", "c"), ("state", "a b&c")));
        Assert.Equal("https://a.example/cb?x=1&code=c", IssuerRules.WithQuery("https://a.example/cb?x=1", ("code", "c"), ("state", null)));
    }

    [Fact]
    public void The_public_address_is_https_or_localhost_and_never_has_a_trailing_slash_or_a_query()
    {
        Assert.Equal("https://julos.example", IssuerRules.CheckIssuer(" https://julos.example/ ").Issuer);
        Assert.Equal("http://localhost:8080", IssuerRules.CheckIssuer("http://localhost:8080").Issuer);
        Assert.Null(IssuerRules.CheckIssuer("http://julos.example").Issuer);
        Assert.Null(IssuerRules.CheckIssuer("https://julos.example/?a=b").Issuer);
        Assert.Null(IssuerRules.CheckIssuer(null).Issuer);
    }

    [Theory]
    [InlineData("64:ff9b::7f00:1")]                 // NAT64 with the loopback inside
    [InlineData("64:ff9b::a9fe:a9fe")]              // NAT64 with the metadata address inside
    [InlineData("64:ff9b::808:808")]                // NAT64 with a public address inside: the whole range is shut
    [InlineData("64:ff9b:1::a00:1")]                // the local-use NAT64 range
    [InlineData("2002:7f00:1::")]                   // 6to4 with the loopback inside
    [InlineData("2002:a9fe:a9fe::1")]               // 6to4 with the metadata address inside
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]   // Teredo
    public void The_ranges_that_carry_an_IPv4_address_are_never_reachable_even_in_development(string address)
    {
        var ip = System.Net.IPAddress.Parse(address);
        foreach (var policy in new[] { new IssuerNetPolicy(false, false), new IssuerNetPolicy(true, false), new IssuerNetPolicy(true, true) })
            Assert.False(IssuerNet.Allowed(ip, policy), address);
    }

    [Theory]
    [InlineData("2001:db8::1")]                     // documentation range next door to Teredo is not one of them
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2003::1")]
    [InlineData("64:ff9a::1")]
    [InlineData("8.8.8.8")]
    public void Other_public_addresses_stay_reachable(string address) =>
        Assert.True(IssuerNet.Allowed(System.Net.IPAddress.Parse(address), new IssuerNetPolicy(false, false)), address);
}
