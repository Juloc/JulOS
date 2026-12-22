using System.Net;
using System.Text.Json;
using JulOS.Hub;

namespace JulOS.Google;

/// <summary>
/// The call to a linked app about the Google grant of one person (decision 146): <c>POST {origin}/api/auth/hub/google-grant</c> with the form field <c>token</c>, signed like the logout token. It goes only to the REGISTERED origin of the link, under
/// the network policy of the logout token (<see cref="IssuerNet"/>: the address is checked when it is connected to; a local network only with the app's tick), follows no redirect, reads at most <see cref="GooglePaths.GrantAnswerCap"/> bytes and
/// waits at most <see cref="Timeout"/>. Anything but <c>200</c> with the one boolean asked for is "not reached" (null). The token is in no log line.
/// </summary>
public sealed class GoogleGrantCaller(IssuerKeys keys, IssuerHttp http, TimeProvider clock, ILogger<GoogleGrantCaller> log)
{
    /// <summary>How long one app has to say whether it holds a connection. Settable for tests only.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long one app has to end it: it may first ask JulOS for the metadata and the client, then Google. Too short a wait would say "not reached" of an app that did it. Settable for tests only.</summary>
    public TimeSpan RevokeTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public async Task<bool?> AskAsync(GoogleTarget app, string? issuer, Guid sub, string action, CancellationToken ct)
    {
        if (issuer is null || app.ClientId is null) return null;
        var url = app.Origin.TrimEnd('/') + GooglePaths.AppGrantPath;
        if (IssuerRules.BackchannelProblem(url, issuer, app.AllowPrivate) is not null) return null;
        try
        {
            var signing = await keys.ActiveAsync(app.Alg, ct);
            var token = IssuerTokens.CreateGoogleGrant(new GoogleGrantClaims(issuer, app.ClientId, sub.ToString(), clock.GetUtcNow(), IssuerRules.NewJti(), action), signing);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(action == Revoke ? RevokeTimeout : Timeout);
            using var client = http.Create(IssuerNetPolicy.For(app.AllowPrivate, issuer));
            // the client's own five seconds are the logout token's: here the limit above is the one that counts, else a slow revoke that worked would be "not reached"
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            using var body = new FormUrlEncodedContent([new("token", token)]);
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
            // the wait holds whatever the transport does with the cancellation
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).WaitAsync(limit.Token);
            if (response.StatusCode != HttpStatusCode.OK) return Missed(app, "http " + (int)response.StatusCode);
            return await ReadAsync(response, action == Revoke ? "revoked" : "connected", limit.Token).WaitAsync(limit.Token) is { } yes ? yes : Missed(app, "answer");
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return Missed(app, e is OperationCanceledException ? "timeout" : e.GetType().Name); }
    }

    public const string Status = "status", Revoke = "revoke";

    private bool? Missed(GoogleTarget app, string why)
    {
        log.LogWarning("The order about the Google access did not reach {App} ({Why})", app.Name, why);
        return null;
    }

    private static async Task<bool?> ReadAsync(HttpResponseMessage response, string field, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > GooglePaths.GrantAnswerCap) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[GooglePaths.GrantAnswerCap + 1];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        if (length > GooglePaths.GrantAnswerCap) return null;
        try
        {
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(field, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        }
        catch (JsonException) { return null; }
    }
}
