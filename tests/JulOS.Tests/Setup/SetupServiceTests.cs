using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Setup;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Setup;

/// <summary>
/// <c>StartDomainSetup</c> and <c>ReadDomainSetup</c> (decision 128): the owner alone, the key from the connection the start package made (sealed by the base), Caddy's refusals as codes with texts, and a history line without the provider's token. Caddy is the stand-in of its
/// contract (<see cref="FakeCaddy"/>); the centre is the made-up imported install. There is no page, so the services are run the way a page does, with the person's own session. Every address, key and token is made up (SEC-06).
/// </summary>
public class SetupServiceTests
{
    private const string Origin = "https://caddy.example.com", Inner = "http://caddy-app:8080";

    private sealed class Rig(IssuerHost host, FakeCaddy caddy) : IAsyncDisposable
    {
        public IssuerHost Host { get; } = host;
        public FakeCaddy Caddy { get; } = caddy;

        public static async Task<Rig> StartAsync(bool withKey = true)
        {
            var fake = new FakeCaddy(CaddySetupTests.Key);
            var host = await IssuerHost.StartAsync(more: s => s.AddSingleton(new SetupHttp { Create = _ => new HttpClient(fake) }));
            if (withKey)
            {
                var store = host.Kit.App.Services.GetRequiredService<AppConnectionStore>();
                await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
                Assert.True(await store.SaveAsync(tx, Origin, "app", "Caddy", Inner, CaddySetupTests.Key, ["setup"], "caddy-app", null, null, null, null, null, null, CancellationToken.None));
                await tx.CommitAsync(CancellationToken.None);
            }
            return new Rig(host, fake);
        }

        /// <param name="pressed">The purpose of the button that confirmed the step (AUTH-15): the page pipeline sets it for a post whose form carried it; a test that runs the service by itself does the same, through the one method that does it (internal to the base, so by reflection).</param>
        public async Task<Result<TOut>> RunAsync<TIn, TOut>(string session, Func<IServiceProvider, Service<TIn, TOut>> service, TIn input, string? pressed = null)
        {
            await using var scope = Host.Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo(AppKit.Ip, "test agent"));
            await rs.ResolveCallerAsync(session, CancellationToken.None);
            if (pressed is not null) typeof(RequestScope).GetMethod("ConfirmByButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(rs, [pressed]);
            return await rs.Run(service(scope.ServiceProvider), input, CancellationToken.None);
        }

        public Task<Result<SetupStarted>> StartAsync(string session, DomainSetupInput input) => RunAsync(session, s => s.GetRequiredService<StartDomainSetup>(), input, StartDomainSetup.Purpose);
        public Task<Result<SetupStarted>> StartUnpressedAsync(string session, DomainSetupInput input) => RunAsync(session, s => s.GetRequiredService<StartDomainSetup>(), input);
        public Task<Result<SetupStatus>> ReadAsync(string session) => RunAsync(session, s => s.GetRequiredService<ReadDomainSetup>(), default(None));

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static DomainSetupInput Names(string domain = "example.test") =>
        new(domain, "names", null, null, [new("os", "julos:8080", false), new("docker", "docker-app:8080", true), new("caddy", "caddy-app:8080", true)]);

    [Fact]
    public async Task The_owner_hands_over_the_domain_with_the_key_the_start_package_stored_and_reads_how_far_it_is()
    {
        await using var rig = await Rig.StartAsync();
        var owner = await rig.Host.SessionOfAsync(OldInstall.OwnerId);

        var before = await rig.ReadAsync(owner);
        Assert.Equal("setup.not_started", before.Error?.Code);

        var started = await rig.StartAsync(owner, Names());
        Assert.True(started.Ok, started.Error?.Code);
        Assert.Equal(("example.test", 3), (started.Value.Domain, started.Value.Names));
        var post = rig.Caddy.Requests.Last();
        Assert.Equal(CaddySetupTests.Key, post.Bearer);          // opened from the sealed column and sent to Caddy only
        Assert.Equal(["os", "docker", "caddy"], post.Body.GetProperty("names").EnumerateArray().Select(n => n.GetProperty("label").GetString()));

        rig.Caddy.Cert = "issued"; rig.Caddy.Route = "live";
        var status = await rig.ReadAsync(owner);
        Assert.True(status.Ok, status.Error?.Code);
        Assert.Equal(("example.test", "names", 3), (status.Value.Domain, status.Value.Mode, status.Value.Steps.Count));
        Assert.All(status.Value.Steps, s => Assert.Equal(("seen", "issued", "live"), (s.Dns, s.Cert, s.Route)));

        var history = await rig.Host.Data.ScalarAsync<string>("select detail from account_audit where event = 'setup.domain.start'", CancellationToken.None);
        Assert.Equal("example.test mode=names names=3", history);
    }

    [Fact]
    public async Task The_domain_goes_to_caddy_only_after_the_press_of_the_step_AUTH_15()
    {
        await using var rig = await Rig.StartAsync();
        var owner = await rig.Host.SessionOfAsync(OldInstall.OwnerId);
        var asked = await rig.StartUnpressedAsync(owner, Names());
        Assert.Equal("stepup.needed", asked.Error?.Code);
        Assert.Equal(StartDomainSetup.Purpose, asked.Error?.Fields?["purpose"]);
        Assert.Empty(rig.Caddy.Requests);          // nothing went to Caddy
        Assert.True((await rig.StartAsync(owner, Names())).Ok);
    }

    [Fact]
    public async Task Nobody_but_the_owner_may_start_or_read()
    {
        await using var rig = await Rig.StartAsync();
        var member = await rig.Host.SessionOfAsync(OldInstall.MemberId);
        Assert.False((await rig.StartAsync(member, Names())).Ok);
        Assert.False((await rig.ReadAsync(member)).Ok);
        Assert.False((await rig.StartAsync("not-a-session", Names())).Ok);
        Assert.Empty(rig.Caddy.Requests);
    }

    [Fact]
    public async Task Without_the_key_of_the_start_package_there_is_nothing_to_call()
    {
        await using var rig = await Rig.StartAsync(withKey: false);
        var owner = await rig.Host.SessionOfAsync(OldInstall.OwnerId);
        Assert.Equal("setup.off", (await rig.StartAsync(owner, Names())).Error?.Code);
        Assert.Equal("setup.off", (await rig.ReadAsync(owner)).Error?.Code);
        Assert.Empty(rig.Caddy.Requests);
    }

    [Fact]
    public async Task The_refusals_of_caddy_and_its_absence_come_back_as_codes_with_texts_and_leave_no_history()
    {
        await using var rig = await Rig.StartAsync();
        var owner = await rig.Host.SessionOfAsync(OldInstall.OwnerId);
        Assert.Equal("setup.invalid_domain", (await rig.StartAsync(owner, Names("nodots"))).Error?.Code);
        Assert.Equal("setup.provider_required", (await rig.StartAsync(owner, Names() with { Mode = "wildcard" })).Error?.Code);
        Assert.Equal(0, await rig.Host.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'setup.domain.start'", CancellationToken.None));

        Assert.True((await rig.StartAsync(owner, Names())).Ok);
        Assert.Equal("setup.done", (await rig.StartAsync(owner, Names())).Error?.Code);

        rig.Caddy.Reachable = false;
        Assert.Equal("setup.unreachable", (await rig.ReadAsync(owner)).Error?.Code);
    }

    [Fact]
    public async Task A_form_that_is_wrong_in_itself_is_refused_before_caddy_hears_of_it()
    {
        await using var rig = await Rig.StartAsync();
        var owner = await rig.Host.SessionOfAsync(OldInstall.OwnerId);
        foreach (var bad in new[]
        {
            Names() with { Mode = "other" }, Names() with { Domain = "" }, Names() with { Names = [] }, Names() with { Names = null },
            Names() with { Names = [.. Enumerable.Range(0, 11).Select(i => new SetupNameInput("n" + i, "a:1", false))] }, Names() with { Names = [new(null, "a:1", false)] },
        })
            Assert.Equal("invalid", (await rig.StartAsync(owner, bad)).Error?.Code);
        Assert.Empty(rig.Caddy.Requests);
    }
}
