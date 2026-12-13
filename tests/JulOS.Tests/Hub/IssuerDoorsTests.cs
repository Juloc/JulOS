using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Hub;

/// <summary>The doors of the sign-in centre are public (SEC-03) and are listed by the app, so the app puts them into the one list of the base (<c>BaseAppOptions.RawDoors</c>, <see cref="IssuerPaths.RawDoors"/>) and this test keeps the list equal to what the host maps; and the one condition of a valid session that the centre states again is kept equal to the base's.</summary>
public class IssuerDoorsTests
{
    [Fact]
    public async Task The_list_of_doors_is_what_the_host_maps_outside_the_pages_of_the_centre_no_more_and_no_less()
    {
        await using var host = await IssuerHost.StartAsync();
        var mapped = host.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && (t.StartsWith("/oidc/") || t.StartsWith("/.well-known/")))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!)))
            .Where(d => !d.Item2.StartsWith("/oidc/problem") && !d.Item2.StartsWith("/oidc/no-access") && !d.Item2.StartsWith("/oidc/signed-out") && !d.Item2.StartsWith(IssuerPaths.EndSessionConfirm))          // the pages of the centre are pages (the pipeline guards them)
            .OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        var listed = Base.Web.RawDoors.Of(JulOSHost.Options).Where(d => d.Path.StartsWith("/oidc/") || d.Path.StartsWith("/.well-known/")).Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList();
        Assert.NotEmpty(listed);
        Assert.Equal(listed, mapped);
    }

    [Fact]
    public async Task What_the_centre_calls_a_valid_session_is_what_the_base_calls_one()
    {
        await using var host = await IssuerHost.StartAsync();
        var flow = host.Kit.App.Services.GetRequiredService<IssuerFlow>();
        var sessions = host.Kit.App.Services.GetRequiredService<Base.Accounts.SessionStore>();

        async Task<(bool Base, bool Centre)> BothAsync(string? change, Guid? user = null)
        {
            var id = user ?? OldInstall.MemberId;
            var token = await host.SessionOfAsync(id);
            var sessionId = (await host.Data.ScalarAsync<Guid>("select id from sessions where user_id = $1 order by created_at desc limit 1", CancellationToken.None, id));
            if (change is not null) await host.Data.ExecAsync(change.Replace("{id}", sessionId.ToString()), CancellationToken.None);
            await using var scope = host.Kit.App.Services.CreateAsyncScope();
            var scoped = scope.ServiceProvider.GetRequiredService<RequestScope>();
            scoped.Enter();
            var caller = await scoped.ResolveCallerAsync(token, CancellationToken.None);
            return (caller is not null, await flow.SessionAsync(sessionId) is not null);
        }

        Assert.Equal((true, true), await BothAsync(null));
        Assert.Equal((false, false), await BothAsync($"update sessions set last_seen = now() - interval '{Base.Accounts.SessionStore.IdleDays + 1} days' where id = '{{id}}'"));
        Assert.Equal((false, false), await BothAsync($"update sessions set created_at = now() - interval '{Base.Accounts.SessionStore.MaxDays + 1} days' where id = '{{id}}'"));
        Assert.Equal((true, true), await BothAsync($"update sessions set last_seen = now() - interval '{Base.Accounts.SessionStore.IdleDays - 1} days' where id = '{{id}}'"));
        Assert.Equal((false, false), await BothAsync("update users set state = 'blocked' where id = '" + OldInstall.GuestId + "'", OldInstall.GuestId));
    }

    [Fact]
    public async Task A_reload_of_the_key_cache_keeps_the_key_objects_of_unchanged_rows_and_disposes_the_ones_it_dropped_a_reload_later()
    {
        await using var host = await IssuerHost.StartAsync();
        var keys = host.Kit.App.Services.GetRequiredService<IssuerKeys>();
        var first = await keys.ValidationKeysAsync();
        var active = await keys.ActiveAsync();
        Assert.NotEmpty(first);

        host.Clock.Advance(TimeSpan.FromMinutes(2));          // the cache of 30 seconds is stale: the next question reads the rows again
        var again = await keys.ValidationKeysAsync();
        Assert.Equal(first.Count, again.Count);
        for (var i = 0; i < first.Count; i++) Assert.Same(first[i], again[i]);          // nothing was made new, nothing thrown away
        Assert.Same(active, await keys.ActiveAsync());

        // a rotation retires the active key: its row changed, so it is a new object, and the old one is disposed one reload later (a call that still holds it may sign)
        await keys.RotateAsync();
        var rotated = await keys.ActiveAsync();
        Assert.NotSame(active, rotated);
        var old = (Microsoft.IdentityModel.Tokens.ECDsaSecurityKey)active;
        _ = old.ECDsa.ExportParameters(false);          // still usable straight after
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        await keys.ValidationKeysAsync();
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        await keys.ValidationKeysAsync();
        Assert.Throws<ObjectDisposedException>(() => old.ECDsa.ExportParameters(false));
        _ = ((Microsoft.IdentityModel.Tokens.ECDsaSecurityKey)rotated).ECDsa.ExportParameters(false);          // the live one is never touched
    }
}
