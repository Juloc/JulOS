using System.Net;
using System.Text.Json;
using JulOS.Hub;

namespace JulOS.Desktop;

/// <summary>The one HTTP client of the desktop for another server, with the seam a test replaces to reach a stand-in (like <see cref="IssuerHttp"/> and <c>StoreHttp</c>, kept apart so a stand-in of one never answers another).</summary>
public sealed class AboutHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = IssuerHttp.Guarded;
}

/// <summary>
/// Reads <c>/api/about</c> of a linked app (CONTRACT-02) for the widgets it tells (decision 68): <c>GET {origin}/api/about</c>, no key, no cookie. The call is the guarded one (<see cref="IssuerHttp"/>: no redirect, no proxy of the environment, the target is checked after the name is
/// resolved, never loopback or link-local; the local network is allowed because the apps of the family live there), takes 5 seconds at most and the body is read through a stream that stops at <see cref="MaxBytes"/>: an app that sends data without end fills no memory. Only the
/// <c>widgets</c> array of an object answer is kept; what is in it is checked by <c>WidgetCatalog.FromAbout</c> when it is used, never trusted here. Any failure is a null (the old list stays).
/// </summary>
public sealed class AboutClient(AboutHttp http, IssuerSettings? settings)
{
    public const int MaxBytes = 64 * 1024;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The <c>widgets</c> of the app at <paramref name="origin"/> (an empty array when it tells none), or null when it could not be read.</summary>
    public async Task<JsonElement?> WidgetsAsync(string origin, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            using var client = http.Create(IssuerNetPolicy.For(true, settings is null ? null : await settings.GetAsync(ct)));
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;          // the limit is ours, above
            using var request = new HttpRequestMessage(HttpMethod.Get, origin.TrimEnd('/') + "/api/about");
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int n;
            while ((n = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                if (ms.Length + n > MaxBytes) return null;
                ms.Write(buffer, 0, n);
            }
            using var doc = JsonDocument.Parse(ms.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return doc.RootElement.TryGetProperty("widgets", out var w) && w.ValueKind == JsonValueKind.Array ? w.Clone() : JsonDocument.Parse("[]").RootElement.Clone();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException) { return null; }
    }
}
