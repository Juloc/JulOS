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
        var answer = await AppOrderPost.SendAsync(http, issuer, app.Origin, GooglePaths.AppGrantPath, app.AllowPrivate,
            async () => IssuerTokens.CreateGoogleGrant(new GoogleGrantClaims(issuer, app.ClientId, sub.ToString(), clock.GetUtcNow(), IssuerRules.NewJti(), action), await keys.ActiveAsync(app.Alg, ct)),
            action == Revoke ? RevokeTimeout : Timeout, GooglePaths.GrantAnswerCap, ct);
        if (answer.Status != HttpStatusCode.OK) return Missed(app, answer.Why);
        return Read(answer.Body, action == Revoke ? "revoked" : "connected") is { } yes ? yes : Missed(app, "answer");
    }

    public const string Status = "status", Revoke = "revoke";

    private bool? Missed(GoogleTarget app, string why)
    {
        log.LogWarning("The order about the Google access did not reach {App} ({Why})", app.Name, why);
        return null;
    }

    private static bool? Read(byte[]? body, string field)
    {
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(field, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        }
        catch (JsonException) { return null; }
    }
}
