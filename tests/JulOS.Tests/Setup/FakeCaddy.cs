using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace JulOS.Tests.Setup;

/// <summary>
/// Caddy's one-time setup door as its contract says (Caddy 1.0.0-dev.11, ARCHITECTURE.md section 16): the key is the Bearer and is known by the SHA-256 of the whole key (install.json's <c>setup.key_hash</c>); <c>POST /api/apps/v1/setup/domain</c> answers 202 once, then
/// 409 <c>setup_done</c>; <c>GET</c> answers 404 before the first POST, then <c>{domain, mode, steps[{name, dns, cert, route}], error?}</c>; every refusal is <c>{"error": code, "message", "fields"}</c>; only netcup is a provider, mode <c>names</c> needs none. It records every
/// request and never leaves the process. Every address and key here is made up (SEC-06).
/// </summary>
internal sealed class FakeCaddy(string key) : HttpMessageHandler
{
    public sealed record Seen(HttpMethod Method, string Path, JsonElement Body, string? Bearer);

    private readonly string _hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    public List<Seen> Requests { get; } = [];
    public bool Reachable { get; set; } = true;
    public string? Domain { get; private set; }
    public string? Mode { get; private set; }
    public List<string> Labels { get; } = [];
    /// <summary>What the steps say now (a test moves it on); the error is the apply's failure.</summary>
    public string Dns { get; set; } = "seen";
    public string Cert { get; set; } = "waiting";
    public string Route { get; set; } = "waiting";
    public (string Code, string Text)? ApplyError { get; set; }
    /// <summary>Instead of the contract's answer to the GET: a body sent as it is (a server that is wrong on purpose).</summary>
    public string? RawGet { get; set; }

    public bool Accepts(string? bearer) => bearer is not null && Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bearer))) == _hash;

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Refuse(HttpStatusCode status, string code, string field) =>
        Json(status, new { error = code, message = "A text of the other server that never reaches a page.", fields = new Dictionary<string, string> { [field] = code } });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        var bearer = request.Headers.Authorization?.Parameter;
        Requests.Add(new Seen(request.Method, request.RequestUri!.AbsolutePath, body, bearer));
        if (!Reachable) throw new HttpRequestException("down");
        if (!Accepts(bearer)) return Json(HttpStatusCode.Unauthorized, new { error = "unauthorized", message = "no", fields = new { } });
        if (request.RequestUri.AbsolutePath != "/api/apps/v1/setup/domain") return Json(HttpStatusCode.Forbidden, new { error = "forbidden", message = "no", fields = new { } });

        if (request.Method == HttpMethod.Get)
        {
            if (RawGet is { } raw) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(raw, Encoding.UTF8, "application/json") };
            if (Domain is null) return Json(HttpStatusCode.NotFound, new { error = "not_found", message = "no", fields = new { } });
            var steps = Labels.Select(l => new { name = l + "." + Domain, dns = Dns, cert = Cert, route = Route }).ToList();
            return ApplyError is { } e
                ? Json(HttpStatusCode.OK, new { domain = Domain, mode = Mode, steps, error = new { code = e.Code, text = e.Text } })
                : Json(HttpStatusCode.OK, new { domain = Domain, mode = Mode, steps });
        }
        if (request.Method != HttpMethod.Post) return Json(HttpStatusCode.MethodNotAllowed, new { error = "not_found", message = "no", fields = new { } });
        if (Domain is not null) return Refuse(HttpStatusCode.Conflict, "setup_done", "body");

        string? Text(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (body.ValueKind != JsonValueKind.Object) return Refuse(HttpStatusCode.BadRequest, "invalid_request", "body");
        var domain = Text(body, "domain")?.Trim().ToLowerInvariant() ?? "";
        if (domain.Length == 0 || !domain.Contains('.') || domain.EndsWith(".local", StringComparison.Ordinal)) return Refuse(HttpStatusCode.BadRequest, "invalid_domain", "domain");
        var mode = Text(body, "mode");
        if (mode is not ("wildcard" or "names")) return Refuse(HttpStatusCode.BadRequest, "invalid_mode", "mode");
        if (body.TryGetProperty("provider", out var provider))
        {
            if (Text(provider, "kind") is not { } kind || !new[] { "netcup", "cloudflare", "desec", "hetzner", "ionos" }.Contains(kind)) return Refuse(HttpStatusCode.BadRequest, "invalid_provider", "provider");
            if (kind != "netcup") return Refuse(HttpStatusCode.BadRequest, "provider_unsupported", "provider");
            if (!provider.TryGetProperty("token", out var token) || Text(token, "customer_number") is null || Text(token, "api_key") is null || Text(token, "api_password") is null) return Refuse(HttpStatusCode.BadRequest, "invalid_token", "provider.token");
        }
        else if (mode == "wildcard") return Refuse(HttpStatusCode.BadRequest, "provider_required", "provider");
        if (!body.TryGetProperty("names", out var names) || names.ValueKind != JsonValueKind.Array || names.GetArrayLength() is < 1 or > 10) return Refuse(HttpStatusCode.BadRequest, "invalid_names", "names");
        var labels = new List<string>();
        foreach (var n in names.EnumerateArray())
        {
            var label = Text(n, "label");
            var upstream = Text(n, "upstream");
            if (label is null || upstream is null || !upstream.Contains(':') || labels.Contains(label) || !n.TryGetProperty("protected", out var p) || p.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Refuse(HttpStatusCode.BadRequest, "invalid_names", "names");
            labels.Add(label);
        }
        (Domain, Mode) = (domain, mode);
        Labels.AddRange(labels);
        return Json(HttpStatusCode.Accepted, new { setup = "running" });
    }
}
