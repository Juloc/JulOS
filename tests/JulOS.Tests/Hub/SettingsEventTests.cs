using JulOS.Tests.Import;
using Base.Data;
using JulOS.Hub;
using Microsoft.IdentityModel.JsonWebTokens;

namespace JulOS.Tests.Hub;

/// <summary>"Set once in JulOS, valid everywhere" (decision 165): what the apps of the family hear of a person at sign-in and when one of the five settings changes.</summary>
public sealed class SettingsEventTests
{
    private const string Set = "insert into user_settings (user_id, key, value) values ($1, $2, to_jsonb($3::text)) on conflict (user_id, key) do update set value = excluded.value";

    private static Task SetAsync(IssuerHost host, string key, string value) => host.Data.ExecAsync(Set, CancellationToken.None, OldInstall.MemberId, key, value);

    private static Dictionary<string, object> Ui(JsonWebToken jwt) =>
        System.Text.Json.JsonDocument.Parse(jwt.GetPayloadValue<System.Text.Json.JsonElement>("base_ui").GetRawText()).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.GetString()!);

    [Fact]
    public async Task The_id_token_of_an_app_of_the_family_says_what_the_person_set_and_nothing_else()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var bare = await host.VerifyAsync((await host.SignInAsync(session)).IdToken);
        foreach (var claim in new[] { "locale", "zoneinfo", "base_ui" }) Assert.False(bare.TryGetPayloadValue<object>(claim, out _), claim);

        foreach (var (key, value) in new[] { ("lang", "de"), ("zone", "Europe/Berlin"), ("scheme", "dark"), ("accent", "#00897b"), ("density", "app"), ("ai.tools", "off") }) await SetAsync(host, key, value);
        var jwt = await host.VerifyAsync((await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId))).IdToken);
        Assert.Equal("de", jwt.GetPayloadValue<string>("locale"));
        Assert.Equal("Europe/Berlin", jwt.GetPayloadValue<string>("zoneinfo"));
        Assert.Equal(new Dictionary<string, object> { ["scheme"] = "dark", ["accent"] = "#00897b" }, Ui(jwt));
    }

    [Fact]
    public async Task A_change_tells_every_app_the_person_is_signed_in_to_once_with_the_values_of_that_moment()
    {
        await using var host = await IssuerHost.StartAsync();
        await SetAsync(host, "lang", "de");                 // signed in nowhere: nobody to tell
        Assert.Equal(0, await host.DeliverAsync());
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));

        await SetAsync(host, "lang", "de");                 // saved again, not changed
        await SetAsync(host, "ai.tools", "off");            // not one of the five
        Assert.Equal(0, await host.DeliverAsync());
        await SetAsync(host, "lang", "en");
        await SetAsync(host, "scheme", "light");
        Assert.Equal(1, await host.DeliverAsync());
        var (url, token) = Assert.Single(host.Posted);
        Assert.Equal(OldInstall.AppBackchannel, url.ToString());
        Assert.StartsWith("settings_token=", Assert.Single(host.Bodies));
        var jwt = await host.VerifyAsync(token);
        Assert.Equal("settings+jwt", jwt.Typ);
        Assert.Equal(OldInstall.MemberSub.ToString(), jwt.Subject);
        Assert.Equal("en", jwt.GetPayloadValue<string>("locale"));
        Assert.Equal(new Dictionary<string, object> { ["scheme"] = "light" }, Ui(jwt));
        Assert.Contains(IssuerTokens.SettingsEvent, jwt.GetPayloadValue<System.Text.Json.JsonElement>("events").GetRawText());
        Assert.False(jwt.TryGetPayloadValue<object>("nonce", out _));
        Assert.False(jwt.TryGetPayloadValue<object>("sid", out _));
        Assert.Equal(0, await host.CountAsync("select count(*) from account_audit where event like 'oidc.logout%'"));

        // cleared: sent as absent
        await host.Data.ExecAsync("delete from user_settings where user_id = $1 and key = 'lang'", CancellationToken.None, OldInstall.MemberId);
        Assert.Equal(1, await host.DeliverAsync());
        Assert.False((await host.VerifyAsync(host.Posted[^1].Token)).TryGetPayloadValue<object>("locale", out _));
    }

    [Fact]
    public async Task An_app_that_does_not_take_the_event_is_tried_again_like_a_logout_and_never_holds_a_sign_out_back()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        await host.SignInAsync(session);
        host.AppAnswer = () => new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        await SetAsync(host, "lang", "en");
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Equal(0, await host.DeliverAsync());          // not due yet, as a logout
        host.AppAnswer = () => new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
        await host.Data.ExecAsync("delete from sessions where user_id = $1", CancellationToken.None, OldInstall.MemberId);
        Assert.Equal(1, await host.DeliverAsync());          // the sign-out goes at once
        Assert.StartsWith("logout_token=", host.Bodies[^1]);
        host.Clock.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, await host.DeliverAsync());
        Assert.StartsWith("settings_token=", host.Bodies[^1]);
    }
}
