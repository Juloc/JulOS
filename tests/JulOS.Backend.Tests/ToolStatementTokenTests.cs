using System.Text.Json;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Backend.Tests;

/// <summary>
/// The hub statement for a tool call (docs/TOOL-STATEMENTS.md): typ tool+jwt, ES256, the claims base reads, 30 seconds of life, and never usable as an id_token_hint.
/// </summary>
public sealed class ToolStatementTokenTests
{
    private static ToolStatementClaims Claims(DateTimeOffset at, bool stp = false, string mode = "read") =>
        new("https://hub.example.com", "https://notes.example.com", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "ai", "client-1", "Claude Code", "save_item", ToolArgs.Fingerprint("""{"title":"x"}"""), mode, stp, OidcRules.NewJti(), at);

    [Fact]
    public async Task The_statement_has_the_header_the_claims_and_a_life_of_30_seconds_and_its_signature_checks_against_the_published_keys()
    {
        await using var rig = await OidcRig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var key = await rig.Keys.ActiveAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var c = Claims(now, stp: true, mode: "approved");
        var jwt = OidcTokens.CreateToolStatement(c, key);

        var parsed = new JsonWebToken(jwt);
        Assert.Equal("ES256", parsed.Alg);
        Assert.Equal("tool+jwt", parsed.Typ);
        Assert.Equal(key.KeyId, parsed.Kid);
        Assert.Equal(c.Issuer, OidcTokens.Claim(parsed, "iss"));
        Assert.Equal(c.Audience, OidcTokens.Claim(parsed, "aud"));
        Assert.Equal(c.Subject, OidcTokens.Claim(parsed, "sub"));
        Assert.Equal("ai", OidcTokens.Claim(parsed, "azp"));
        Assert.Equal("save_item", OidcTokens.Claim(parsed, "tool"));
        Assert.Equal(c.Args, OidcTokens.Claim(parsed, "args"));
        Assert.Equal(43, c.Args.Length);
        Assert.Equal("approved", OidcTokens.Claim(parsed, "mode"));
        Assert.Equal(c.Jti, OidcTokens.Claim(parsed, "jti"));
        Assert.True(OidcTokens.Claim(parsed, "jti")!.Length >= 22);
        Assert.True(parsed.TryGetPayloadValue<bool>("stp", out var stp) && stp);
        using var doc = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(jwt.Split('.')[1])));
        Assert.Equal("client-1", doc.RootElement.GetProperty("cli").GetProperty("id").GetString());
        Assert.Equal("Claude Code", doc.RootElement.GetProperty("cli").GetProperty("name").GetString());
        Assert.Equal(30, doc.RootElement.GetProperty("exp").GetInt64() - doc.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("aud").ValueKind);                // exactly one string: base refuses a list
        Assert.False(doc.RootElement.TryGetProperty("nonce", out _) || doc.RootElement.TryGetProperty("sid", out _) || doc.RootElement.TryGetProperty("events", out _));

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            IssuerSigningKeys = await rig.Keys.ValidationKeysAsync(ct), ValidAlgorithms = [OidcTokens.Alg], ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false, RequireSignedTokens = true,
        });
        Assert.True(result.IsValid);
        // a statement made without stp has no such claim (an absent claim is false)
        Assert.False(new JsonWebToken(OidcTokens.CreateToolStatement(Claims(now), key)).TryGetPayloadValue<bool>("stp", out _));
    }

    [Fact]
    public async Task A_tampered_statement_does_not_check_and_a_statement_is_refused_as_an_id_token_hint()
    {
        await using var rig = await OidcRig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var key = await rig.Keys.ActiveAsync(ct);
        var keys = await rig.Keys.ValidationKeysAsync(ct);
        var jwt = OidcTokens.CreateToolStatement(Claims(DateTimeOffset.UtcNow), key);

        // another payload under the same signature is no statement
        var parts = jwt.Split('.');
        var forged = parts[0] + "." + Base64UrlEncoder.Encode(System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1])).Replace("\"read\"", "\"freed\""))) + "." + parts[2];
        var check = await new JsonWebTokenHandler().ValidateTokenAsync(forged, new TokenValidationParameters { IssuerSigningKeys = keys, ValidAlgorithms = [OidcTokens.Alg], ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false });
        Assert.False(check.IsValid);

        // the statement carries the hub's own iss and a sub, signed with the right key: as an id_token_hint it would pass every check but the type
        Assert.Null(await OidcTokens.ReadHintAsync(jwt, "https://hub.example.com", keys));
        // control: a real id token is still read as a hint, so the refusal above is the statement's type and not a broken setup
        var app = await rig.AddAppAsync();
        var signed = await rig.SignInAsync(app);
        Assert.NotNull(await OidcTokens.ReadHintAsync(signed.IdToken, OidcServer.Issuer, keys));
        // through the service the same way (the end-session door)
        var statement = OidcTokens.CreateToolStatement(Claims(DateTimeOffset.UtcNow) with { Issuer = OidcServer.Issuer, Audience = app.ClientId }, key);
        Assert.Null(await rig.Server.Services.GetRequiredService<OidcService>().ReadHintAsync(statement, ct));
    }
}
