using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using JulOS.Google;
using JulOS.Tests.Import;
using JulOS.Tests.Links;

namespace JulOS.Tests.Google;

/// <summary>
/// The made-up install the tests of the one return address and of the end of the grant run on: the centre with its public address, a stored Google client, and linked apps written straight into <c>connected_apps</c> (Todo and Notes hold the right google, Third does
/// not). Every key, app, id and secret is made up (SEC-06).
/// </summary>
internal sealed class GoogleWorld : IAsyncDisposable
{
    public const string Todo = "https://todo.example.com", Notes = "https://notes.example.com", Third = "https://third.example.com";
    public const string ClientId = "123456789-throwaway.apps.example.com", Secret = "GOCSPX-throwaway-secret-0123456789";

    public LinksHost Host = null!;
    public readonly string Key = ConnectRules.NewKey(), KeyNotes = ConnectRules.NewKey(), KeyThird = ConnectRules.NewKey();
    public Guid TodoId, NotesId, ThirdId;

    public static string Hub => OldInstall.IssuerAddress;
    public static string HubCallback => Hub + "/outside/google/callback";

    public static async Task<GoogleWorld> StartAsync(bool client = true, Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? more = null)
    {
        var w = new GoogleWorld { Host = await LinksHost.StartAsync(more: more) };
        w.TodoId = await w.ConnectAsync(Todo, w.Key, "Todo", "google,report");
        w.NotesId = await w.ConnectAsync(Notes, w.KeyNotes, "Notes", "google");
        w.ThirdId = await w.ConnectAsync(Third, w.KeyThird, "Third", "report,notify,tools");
        if (client) await w.SaveClientAsync();
        return w;
    }

    public async Task<Guid> ConnectAsync(string origin, string key, string name, string scopes)
    {
        var id = Guid.NewGuid();
        await Host.Centre.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, $3, $4, $5, $6, now(), 'app', $7)",
            CancellationToken.None, id, origin, name, origin + "/connect/back", scopes.Split(','), ConnectRules.Hash(key), Hub);
        return id;
    }

    /// <summary>The owner saves a made-up client through the page (the press of "Really?" included).</summary>
    public async Task SaveClientAsync(params string[] redirectUris)
    {
        var json = JsonSerializer.Serialize(new { web = new { client_id = ClientId, client_secret = Secret, redirect_uris = redirectUris.Length == 0 ? [HubCallback] : redirectUris } });
        Assert.Equal(HttpStatusCode.SeeOther, (await Host.PostAsync(GooglePage.Address, Host.Owner, OldInstall.OwnerId, ("client_json", json))).Status);
    }

    public sealed record Answer(HttpStatusCode Status, JsonElement Body, string Raw, string? CacheControl, string? RetryAfter)
    {
        public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
    }

    /// <summary>A registration of a start, as an app's server sends it.</summary>
    public async Task<Answer> RegisterAsync(string? key, string body, Action<HttpRequestMessage>? change = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, GooglePaths.ReturnPath) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        change?.Invoke(request);
        using var response = await Host.Centre.Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
        return new Answer(response.StatusCode, json, raw, response.Headers.CacheControl?.ToString(), response.Headers.TryGetValues("Retry-After", out var ra) ? ra.First() : null);
    }

    public static string Body(string origin, string state) => JsonSerializer.Serialize(new { origin, state = ConnectRules.Hash(state) });

    /// <summary>A fresh state as an app makes it (43 characters base64url).</summary>
    public static string NewState() => ConnectRules.NewState();

    public Task<Answer> StartAsync(string state, string origin = Todo, string? key = null) => RegisterAsync(key ?? Key, Body(origin, state));

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
