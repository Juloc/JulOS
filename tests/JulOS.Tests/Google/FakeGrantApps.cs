using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using JulOS.Hub;

namespace JulOS.Tests.Google;

/// <summary>
/// The linked apps' half of the order about the Google grant as a test sees it (the door <c>POST /api/auth/hub/google-grant</c> of an app): records what it was sent and answers by the app's address. Without an answer of its own an app says
/// it is connected and, asked to revoke, that Google confirmed.
/// </summary>
internal sealed class FakeGrantApps : HttpMessageHandler
{
    public sealed record Call(Uri Url, string? Method, string? ContentType, string Token, DateTimeOffset At)
    {
        public JsonWebToken Jwt => new(Token);
        public string Action => Jwt.GetPayloadValue<string>("action");
        public string Origin => Url.GetLeftPart(UriPartial.Authority);
    }

    public ConcurrentQueue<Call> Calls { get; } = new();

    public ConcurrentQueue<IssuerNetPolicy> Policies { get; } = new();

    public ConcurrentDictionary<string, Func<Call, CancellationToken, Task<HttpResponseMessage>>> Answer { get; } = new();

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public void Says(string origin, string body, HttpStatusCode status = HttpStatusCode.OK) => Answer[origin] = (_, _) => Task.FromResult(Json(body, status));

    /// <summary>An app that never answers, whatever happens to the request.</summary>
    public void Hangs(string origin) => Answer[origin] = async (_, _) => { await Task.Delay(Timeout.InfiniteTimeSpan); throw new InvalidOperationException(); };

    public void Fails(string origin) => Answer[origin] = (_, _) => throw new HttpRequestException("not reachable");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var form = request.Content is null ? [] : QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(ct));
        var call = new Call(request.RequestUri!, request.Method.Method, request.Content?.Headers.ContentType?.MediaType, form.TryGetValue("token", out var t) ? t.ToString() : "", DateTimeOffset.UtcNow);
        Calls.Enqueue(call);
        if (Answer.TryGetValue(call.Origin, out var answer)) return await answer(call, ct);
        return Json(call.Action == "status" ? """{"connected":true}""" : """{"revoked":true}""");
    }
}
