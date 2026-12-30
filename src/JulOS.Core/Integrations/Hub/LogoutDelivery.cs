using System.Net;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Hub;

/// <summary>What one delivery of a logout token came to.</summary>
public enum DeliveryOutcome
{
    /// <summary>The app took it (200 or 204).</summary>
    Delivered,
    /// <summary>The app was not reached (no connection, no answer, a 5xx, a redirect, 408 or 429): try again later, and hold its other tokens back meanwhile.</summary>
    Failed,
    /// <summary>The app answered and refused THIS token (another 4xx): try it again later, the other tokens of the app go on.</summary>
    Refused,
    /// <summary>The app has no address, or the stored one is not allowed any more: nothing is ever sent, the entry is done.</summary>
    Skipped,
    /// <summary>Issuer or signing key are missing for now: later, and no try is counted.</summary>
    NotReady,
}

/// <summary>
/// Sends the logout token of one queue entry to the registered address of its app (OpenID Connect Back-Channel Logout 1.0): a POST with the signed token as the form field <c>logout_token</c>, to that address and no other. Only the head of the answer counts, the
/// body is never read (an app that sends data without end fills no memory; disposing closes the connection); 3xx is a failure (nothing is followed). What went wrong stays in the server's log: the history and the queue say only "failed", else the status of the
/// target address would let whoever enters an address query the network from the inside.
/// </summary>
public sealed class LogoutDelivery(IssuerKeys keys, IssuerHttp http, ILogger<LogoutDelivery> log)
{
    public async Task<(DeliveryOutcome Outcome, string Result)> DeliverAsync(LogoutJob job, string? issuer, DateTimeOffset now, CancellationToken ct, IReadOnlyDictionary<string, string>? look = null)
    {
        if (job.Uri is null) return (DeliveryOutcome.Skipped, "no_uri");
        if (issuer is null) return (DeliveryOutcome.NotReady, "waiting");
        // the stored address is not allowed any more (the issuer is no http localhost any more, for example): for good, nothing is sent
        if (IssuerRules.BackchannelProblem(job.Uri, issuer, job.AllowPrivate) is not null) return (DeliveryOutcome.Skipped, "failed: not allowed");
        string detail;
        try
        {
            SecurityKey signing;
            try { signing = await keys.ActiveAsync(job.Alg, ct); }
            catch (IssuerKeysUnusableException) { return (DeliveryOutcome.NotReady, "waiting"); }
            // the same way for both events, each with its own token and its own form field (decision 165)
            var (field, token) = job.Settings
                ? ("settings_token", IssuerTokens.CreateSettingsToken(new SettingsTokenClaims(issuer, job.ClientId, job.Sub.ToString(), now, IssuerRules.NewJti(), look ?? new Dictionary<string, string>()), signing))
                : ("logout_token", IssuerTokens.CreateLogoutToken(new LogoutTokenClaims(issuer, job.ClientId, job.Sub.ToString(), job.Sid, now, IssuerRules.NewJti(), job.AccessEnded), signing));
            using var client = http.Create(IssuerNetPolicy.For(job.AllowPrivate, issuer));
            using var body = new FormUrlEncodedContent([new(field, token)]);
            using var request = new HttpRequestMessage(HttpMethod.Post, job.Uri) { Content = body };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent) return (DeliveryOutcome.Delivered, "ok");
            // nothing left to end: the app says the session is not there any more
            if (await SessionUnknownAsync(response, ct)) return (DeliveryOutcome.Delivered, "ok");
            detail = "http " + (int)response.StatusCode;
            if ((int)response.StatusCode is >= 400 and < 500 and not (408 or 429))
            {
                log.LogWarning("The {Kind} token for {App} was refused ({Detail}), try {N}", job.Settings ? "settings" : "logout", job.AppName, detail, job.Attempts + 1);
                return (DeliveryOutcome.Refused, "failed");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (TaskCanceledException) { detail = "timeout"; }
        catch (HttpRequestException e) { detail = "unreachable: " + e.Message; }
        catch (Exception e) { log.LogWarning(e, "The {Kind} token for {App} was not delivered", job.Settings ? "settings" : "logout", job.AppName); detail = "error"; }
        log.LogWarning("The {Kind} token for {App} was not delivered ({Detail}), try {N}", job.Settings ? "settings" : "logout", job.AppName, detail, job.Attempts + 1);
        return (DeliveryOutcome.Failed, "failed");
    }

    /// <summary>
    /// "410 Gone", or "400"/"404" whose JSON body names the session as unknown (<c>{"error":"unknown_sid"}</c>, <c>unknown_session</c>, <c>session_not_found</c>). A bare 404 does not count: a wrong address answers so too. At most 1 kB of the body is read.
    /// </summary>
    private static async Task<bool> SessionUnknownAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Gone) return true;
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.NotFound)) return false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[1024];
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token);
            using var doc = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, read));
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e)
                && e.ValueKind == System.Text.Json.JsonValueKind.String && e.GetString() is "unknown_sid" or "unknown_session" or "session_not_found";
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }
}
