using System.Net;
using Base.Data;
using JulOS.Google;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Google;

/// <summary>
/// The registration of the start of a connect (decision 145, <c>POST /api/apps/v1/google-return</c>): the key of a live link with the right google, a body of exactly two fields, the origin of THIS link, one row for ten minutes, every error of the contract with its code.
/// </summary>
public class GoogleStartTests
{
    [Fact]
    public async Task The_list_of_the_start_door_is_what_the_host_maps()
    {
        await using var w = await GoogleWorld.StartAsync(client: false);
        var mapped = w.Host.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText == GooglePaths.ReturnPath)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).ToList();
        Assert.Equal(GooglePaths.ReturnDoors.Select(d => (d.Method, d.Path)).ToList(), mapped);
    }

    [Fact]
    public async Task A_start_with_the_right_answers_JulOSs_public_address_and_keeps_one_row_for_ten_minutes()
    {
        await using var w = await GoogleWorld.StartAsync();
        var state = GoogleWorld.NewState();
        // another Host header changes nothing: the address is the setting of the centre, never the request
        var answer = await w.RegisterAsync(w.Key, GoogleWorld.Body(GoogleWorld.Todo, state), r => r.Headers.Host = "evil.example.com");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal("no-store", answer.CacheControl);
        Assert.Equal(["expiresIn", "redirectUri"], answer.Body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(GoogleWorld.HubCallback, answer.Body.GetProperty("redirectUri").GetString());
        Assert.Equal(600, answer.Body.GetProperty("expiresIn").GetInt32());
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from google_returns where connected_app_id = $1 and origin = $2 and state_hash = $3 and expires_at = created_at + interval '10 minutes'",
            w.TodoId, GoogleWorld.Todo, Base.Accounts.ConnectRules.Hash(state)));
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_returns where google_returns::text like '%' || $1 || '%'", state));
    }

    [Fact]
    public async Task A_start_by_an_app_without_the_right_is_403_and_keeps_nothing()
    {
        await using var w = await GoogleWorld.StartAsync();
        var answer = await w.StartAsync(GoogleWorld.NewState(), GoogleWorld.Third, w.KeyThird);
        Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
        Assert.Equal("forbidden", answer.Code);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_returns"));
    }

    [Fact]
    public async Task A_start_with_a_wrong_or_revoked_key_or_none_is_401_and_keeps_nothing()
    {
        await using var w = await GoogleWorld.StartAsync();
        var body = GoogleWorld.Body(GoogleWorld.Todo, GoogleWorld.NewState());
        foreach (var key in new[] { null, "wrong", "cak_not-a-key-of-anybody" })
        {
            var answer = await w.RegisterAsync(key, body);
            Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
            Assert.Equal("unauthorized", answer.Code);
        }
        await w.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", CancellationToken.None, w.TodoId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.RegisterAsync(w.Key, body)).Status);
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_returns"));
    }

    [Fact]
    public async Task A_start_with_another_links_origin_is_409_origin()
    {
        await using var w = await GoogleWorld.StartAsync();
        foreach (var origin in new[] { GoogleWorld.Notes, "https://evil.example.com", GoogleWorld.Todo + "/", "https://TODO.example.com", GoogleWorld.Todo + ":443" })
        {
            var answer = await w.StartAsync(GoogleWorld.NewState(), origin);
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal("origin", answer.Code);
        }
        Assert.Equal(0, await w.Host.CountAsync("select count(*) from google_returns"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"origin":"https://todo.example.com"}""")]
    [InlineData("""{"origin":"https://todo.example.com","state":"short"}""")]
    [InlineData("""{"origin":"https://todo.example.com","state":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}""")]
    [InlineData("""{"origin":1,"state":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"origin":"https://todo.example.com","state":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","more":1}""")]
    [InlineData("""{"origin":"https://todo.example.com","state":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","state":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}""")]
    public async Task A_body_that_is_not_exactly_the_two_fields_is_400_invalid(string body)
    {
        await using var w = await GoogleWorld.StartAsync(client: false);
        var answer = await w.RegisterAsync(w.Key, body);
        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Equal("invalid", answer.Code);
    }

    [Fact]
    public async Task With_no_Google_client_a_start_is_404_not_set_and_with_no_public_address_503_and_a_known_state_409()
    {
        await using var w = await GoogleWorld.StartAsync(client: false);
        var state = GoogleWorld.NewState();
        var none = await w.StartAsync(state);
        Assert.Equal(HttpStatusCode.NotFound, none.Status);
        Assert.Equal("not_set", none.Code);

        await w.SaveClientAsync();
        Assert.Equal(HttpStatusCode.OK, (await w.StartAsync(state)).Status);
        var again = await w.StartAsync(state);
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("state", again.Code);
        Assert.Equal("state", (await w.StartAsync(state, GoogleWorld.Notes, w.KeyNotes)).Code);          // another link cannot take a known one either

        await w.Host.Centre.Data.ExecAsync("delete from instance_settings where key = 'oidc.issuer'", CancellationToken.None);
        var nowhere = await w.StartAsync(GoogleWorld.NewState());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, nowhere.Status);
        Assert.Equal("unavailable", nowhere.Code);
    }

    [Fact]
    public async Task The_61st_start_in_an_hour_is_429_with_Retry_After_for_that_link_alone_and_old_rows_are_swept()
    {
        await using var w = await GoogleWorld.StartAsync();
        for (var i = 0; i < GooglePaths.StartsPerHour; i++) Assert.Equal(HttpStatusCode.OK, (await w.StartAsync(GoogleWorld.NewState())).Status);
        var over = await w.StartAsync(GoogleWorld.NewState());
        Assert.Equal(HttpStatusCode.TooManyRequests, over.Status);
        Assert.Equal("rate_limited", over.Code);
        Assert.InRange(int.Parse(over.RetryAfter!), 3500, 3600);
        Assert.Equal(HttpStatusCode.OK, (await w.StartAsync(GoogleWorld.NewState(), GoogleWorld.Notes, w.KeyNotes)).Status);
        Assert.Equal(GooglePaths.StartsPerHour + 1, await w.Host.CountAsync("select count(*) from google_returns"));

        w.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.OK, (await w.StartAsync(GoogleWorld.NewState())).Status);
        Assert.Equal(1, await w.Host.CountAsync("select count(*) from google_returns"));          // the old ones went on the way
    }
}
