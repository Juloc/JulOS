using System.Net;

namespace JulOS.Hub;

/// <summary>What came back of one order: the status and at most the capped bytes of the body, or <see cref="Why"/> for what went wrong (never a value of the order).</summary>
public sealed record OrderAnswer(HttpStatusCode? Status, byte[]? Body, string Why);

/// <summary>
/// The one way JulOS sends a signed order to a linked app (the Google grant, decision 146, and the AI switches, base decision 1064): the form field <c>token</c> and nothing else, to the REGISTERED origin only, under the network policy of the logout
/// token (<see cref="IssuerNet"/>: the address is checked when it is connected to; a local network only with the app's tick), no redirect followed, at most <c>cap</c> bytes read, at most <c>timeout</c> waited. The token is in no log line.
/// </summary>
public static class AppOrderPost
{
    public static async Task<OrderAnswer> SendAsync(IssuerHttp http, string issuer, string origin, string path, bool allowPrivate, Func<Task<string>> order, TimeSpan timeout, int cap, CancellationToken ct)
    {
        var url = origin.TrimEnd('/') + path;
        if (IssuerRules.BackchannelProblem(url, issuer, allowPrivate) is not null) return new(null, null, "address");
        try
        {
            var token = await order();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            using var client = http.Create(IssuerNetPolicy.For(allowPrivate, issuer));
            // the client's own five seconds are the logout token's: here the limit above is the one that counts, else a slow revoke that worked would be "not reached"
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            using var body = new FormUrlEncodedContent([new("token", token)]);
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
            // the wait holds whatever the transport does with the cancellation
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).WaitAsync(limit.Token);
            return new(response.StatusCode, await ReadAsync(response, cap, limit.Token).WaitAsync(limit.Token), "http " + (int)response.StatusCode);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(null, null, e is OperationCanceledException ? "timeout" : e.GetType().Name); }
    }

    private static async Task<byte[]?> ReadAsync(HttpResponseMessage response, int cap, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > cap) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[cap + 1];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return length > cap ? null : buffer[..length];
    }
}
