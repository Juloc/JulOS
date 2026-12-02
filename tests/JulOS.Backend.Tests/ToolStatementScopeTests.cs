using System.Net;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Link;
using Microsoft.Extensions.DependencyInjection;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>
/// How the scope <c>statements</c> is granted (docs/TOOL-STATEMENTS.md): never by a tick or a save in the settings, only to the key of the app JulOS is linked to as the AI app, in either order of linking, and a settings save never drops it.
/// </summary>
public sealed class ToolStatementScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> ScopesOfAsync(OidcRig rig, string name) =>
        await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where name = $1", name);

    private static Task SetAiLinkAsync(IServiceProvider sp, string origin) =>
        sp.GetRequiredService<InstanceSettings>().SetAsync(AiLinkService.SettingKey,
            JsonSerializer.Serialize(new AiLinkConfig(origin, null, false, "placeholder", DateTimeOffset.UtcNow), AiLinkJson.Default.AiLinkConfig), Ct);

    [Fact]
    public async Task Saving_the_scopes_of_a_key_in_the_settings_keeps_statements_and_never_grants_it()
    {
        await using var rig = await AppLinkTests.Start();
        var apps = rig.Server.Services.GetRequiredService<AiAppStore>();
        var (ai, _) = await apps.CreateAsync("KI-App", ["tools", "statements"], Ct);
        var (other, _) = await apps.CreateAsync("Calendar", ["tools"], Ct);

        async Task<HttpStatusCode> Save(Guid id, params string[] scopes)
        {
            await AppLinkTests.Fresh(rig, true);
            return (await rig.Http.SendAsync(Req(HttpMethod.Put, $"/api/ai/apps/{id}", rig.Cookie, new { scopes }), Ct)).StatusCode;
        }

        // the page lists no tick for statements, so a save without it must not take it away
        Assert.Equal(HttpStatusCode.NoContent, await Save(ai!.Id, "tools", "notify"));
        Assert.Equal("notify,tools,statements", await ScopesOfAsync(rig, "KI-App"));
        Assert.Equal(HttpStatusCode.NoContent, await Save(ai.Id));                       // all ticks off: the key only unlinks, and still has statements
        Assert.Equal("statements", await ScopesOfAsync(rig, "KI-App"));
        // a save that lists statements cannot grant it to a key that has none
        Assert.Equal(HttpStatusCode.NoContent, await Save(other!.Id, "tools", "statements"));
        Assert.Equal("tools", await ScopesOfAsync(rig, "Calendar"));
        // the error text names it
        Assert.Contains("statements", AiRules.ValidateScopes(["nope"]).Error);
    }

    [Fact]
    public async Task Linking_an_app_that_is_the_AI_app_gives_its_key_statements_and_no_other_key_ever_gets_it_or_keeps_it()
    {
        await using var rig = await AppLinkTests.Start();
        var sp = rig.Server.Services;
        await SetAiLinkAsync(sp, AppLinkTests.Origin);                                    // JulOS is linked to the AI app at this address

        // the AI app connects (order 1: the link to the AI app was made first)
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "KI-App"));
        Assert.Contains("statements", await ScopesOfAsync(rig, "KI-App"));
        Assert.Contains("tools", await ScopesOfAsync(rig, "KI-App"));
        // it stays on a reconnect
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "KI-App"));
        Assert.Contains("statements", await ScopesOfAsync(rig, "KI-App"));

        // another app never gets it, however it connects
        const string other = "https://calendar.example";
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "Calendar", tweak: q => q["return"] = other + "/linked"));
        Assert.DoesNotContain("statements", await ScopesOfAsync(rig, "Calendar"));
        // and one that had it (an older state) loses it when it connects again as an app that is not the AI app
        await rig.Db.ExecAsync("update ai_apps set scopes = array_append(scopes, 'statements') where name = 'Calendar'");
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "Calendar", tweak: q => q["return"] = other + "/linked"));
        Assert.DoesNotContain("statements", await ScopesOfAsync(rig, "Calendar"));
        Assert.Contains("statements", await ScopesOfAsync(rig, "KI-App"));
    }

    [Fact]
    public async Task Linking_JulOS_to_the_AI_app_after_it_connected_gives_the_key_of_that_app_only_statements()
    {
        await using var rig = await AppLinkTests.Start();
        var sp = rig.Server.Services;
        // order 2: both apps connected first, no link to the AI app yet: nobody has statements
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "KI-App"));
        await AppLinkTests.LinkAsync(rig, AppLinkTests.NewAsk(signIn: false, name: "Calendar", tweak: q => q["return"] = "https://calendar.example/linked"));
        Assert.DoesNotContain("statements", await ScopesOfAsync(rig, "KI-App"));
        Assert.DoesNotContain("statements", await ScopesOfAsync(rig, "Calendar"));

        // "KI-App verbinden" completes for the address of the first one (the step CompleteAsync ends with)
        await SetAiLinkAsync(sp, AppLinkTests.Origin);
        await sp.GetRequiredService<AiLinkService>().GrantStatementsAsync(AppLinkTests.Origin, Ct);
        Assert.Contains("statements", await ScopesOfAsync(rig, "KI-App"));
        Assert.Equal("tools", await ScopesOfAsync(rig, "Calendar"));
        // an address no app has connected from gives nothing to anybody
        await sp.GetRequiredService<AiLinkService>().GrantStatementsAsync("https://unknown.example", Ct);
        Assert.Equal("tools", await ScopesOfAsync(rig, "Calendar"));
    }
}
