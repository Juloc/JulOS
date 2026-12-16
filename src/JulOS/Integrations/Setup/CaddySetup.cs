using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Hub;

namespace JulOS.Setup;

/// <summary>The one HTTP client of the setup for another server, with the seam a test replaces to reach a stand-in (like <see cref="IssuerHttp"/>, kept apart so a stand-in of one never answers another).</summary>
public sealed class SetupHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = IssuerHttp.Guarded;
}

/// <summary>A failure of a call to Caddy's setup door: one code (<see cref="SetupCodes.Of"/>): Caddy's own refusal or one of ours. Never a key, never a text of the other server.</summary>
public sealed class CaddySetupException(string code) : Exception(code)
{
    public string Code { get; } = SetupCodes.Of(code);
}

/// <summary>The codes of the setup door (decision 128, Caddy's ARCHITECTURE.md section 16) and the ones this client adds. Anything else is <c>setup_failed</c>, so a text of an outside server never reaches a page.</summary>
public static class SetupCodes
{
    public const string Failed = "setup_failed", NotStarted = "not_started", Off = "setup_off", Unreachable = "setup_unreachable", Unauthorized = "setup_unauthorized", BadAnswer = "setup_bad_answer", RateLimited = "setup_rate_limited";

    /// <summary>The codes Caddy's door answers with (400, 403, 409) and the ones of ours.</summary>
    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        "invalid_request", "invalid_domain", "invalid_mode", "provider_required", "invalid_provider", "provider_unsupported", "invalid_token", "invalid_names", "gate_not_configured", "setup_done", "name_refused", "setup_failed",
        "forbidden", NotStarted, Off, Unreachable, Unauthorized, BadAnswer, RateLimited,
    };

    public static string Of(string? code) => code is not null && Known.Contains(code) ? code : Failed;
}

/// <summary>One name of the setup: the label in front of the domain, where it goes (<c>host:port</c>) and whether it asks for the sign-in.</summary>
public sealed record SetupName(string Label, string Upstream, bool Protected);

/// <summary>The provider of a wildcard setup: its kind (<c>netcup</c> today) and the token members as the provider names them (<c>customer_number</c>, <c>api_key</c>, <c>api_password</c>). Never written to a log or a history.</summary>
public sealed record SetupProvider(string Kind, IReadOnlyDictionary<string, string> Token);

/// <summary>What <c>POST /api/apps/v1/setup/domain</c> carries: mode <c>wildcard</c> (needs a provider) or <c>names</c> (a certificate per name, no provider).</summary>
public sealed record SetupRequest(string Domain, string Mode, SetupProvider? Provider, IReadOnlyList<SetupName> Names);

/// <summary>How far one name is: its address in DNS (<c>waiting</c>, <c>seen</c>, <c>wrong_address</c>), its certificate (<c>waiting</c>, <c>issued</c>, <c>failed</c>) and its route (<c>waiting</c>, <c>live</c>).</summary>
public sealed record SetupStep(string Name, string Dns, string Cert, string Route);

/// <summary>What <c>GET</c> answers: <see cref="Error"/> is the code of a failed apply (only then).</summary>
public sealed record SetupStatus(string Domain, string Mode, IReadOnlyList<SetupStep> Steps, string? Error);

/// <summary>
/// Caddy's one-time setup door (<c>/api/apps/v1/setup/domain</c>, Caddy 1.0.0-dev.11): the key JulOS holds for it is the Bearer, the call is the guarded one (<see cref="IssuerHttp"/>: no redirect, no proxy of the environment, the target is checked after the name is resolved;
/// the Docker network is allowed because Caddy lives there), takes 15 seconds at most and the answer is read through a stream that stops at <see cref="MaxBytes"/>: a server that sends data without end fills no memory. Every failure is a <see cref="CaddySetupException"/> with one
/// fixed code. The body is written by hand (no reflection JSON), and the key stands in no message.
/// </summary>
public sealed class CaddySetup(SetupHttp http, IssuerSettings? settings)
{
    public const string Path = "/api/apps/v1/setup/domain";
    public const int MaxBytes = 64 * 1024;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// <summary>Hands Caddy the domain and the names (answer 202). Throws with Caddy's code (<c>invalid_names</c>, <c>setup_done</c>, ...) or one of ours.</summary>
    public async Task StartAsync(AppConnection caddy, SetupRequest request, CancellationToken ct)
    {
        var (status, root) = await SendAsync(HttpMethod.Post, caddy, Body(request), ct);
        if (status == HttpStatusCode.Accepted) return;
        throw Fail(status, root);
    }

    /// <summary>How far each name is. Throws <c>not_started</c> for a 404 (before the first POST), <c>forbidden</c> for a grant that never did the setup.</summary>
    public async Task<SetupStatus> ReadAsync(AppConnection caddy, CancellationToken ct)
    {
        var (status, root) = await SendAsync(HttpMethod.Get, caddy, null, ct);
        if (status != HttpStatusCode.OK) throw Fail(status, root);
        if (root.ValueKind != JsonValueKind.Object || Text(root, "domain") is not { } domain || Text(root, "mode") is not { } mode || !root.TryGetProperty("steps", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 100)
            throw new CaddySetupException(SetupCodes.BadAnswer);
        var steps = new List<SetupStep>();
        foreach (var s in list.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || Text(s, "name") is not { } name || Text(s, "dns") is not { } dns || Text(s, "cert") is not { } cert || Text(s, "route") is not { } route) throw new CaddySetupException(SetupCodes.BadAnswer);
            steps.Add(new SetupStep(name, Word(dns), Word(cert), Word(route)));
        }
        string? error = null;
        if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object) error = Text(e, "code") is { } code ? SetupCodes.Of(code) : SetupCodes.Failed;
        return new SetupStatus(domain, mode, steps, error);
    }

    /// <summary>The state words are short and plain; anything else is shown as <c>unknown</c>, never as the other server's text.</summary>
    private static string Word(string text) => text is { Length: > 0 and <= 20 } && text.All(c => c is >= 'a' and <= 'z' or '_') ? text : "unknown";

    private static CaddySetupException Fail(HttpStatusCode status, JsonElement root)
    {
        if (status == HttpStatusCode.NotFound) return new(SetupCodes.NotStarted);
        if (status == HttpStatusCode.Unauthorized) return new(SetupCodes.Unauthorized);
        if (status == HttpStatusCode.TooManyRequests) return new(SetupCodes.RateLimited);
        // an error is {"error": code, "message", "fields"}: only the code is read, and only a code we know
        var code = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        if (status == HttpStatusCode.Forbidden && code is null) return new("forbidden");
        return new(code ?? SetupCodes.Failed);
    }

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static string Body(SetupRequest request)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("domain", request.Domain);
            w.WriteString("mode", request.Mode);
            if (request.Provider is { } provider)
            {
                w.WriteStartObject("provider");
                w.WriteString("kind", provider.Kind);
                w.WriteStartObject("token");
                foreach (var (name, value) in provider.Token) w.WriteString(name, value);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteStartArray("names");
            foreach (var n in request.Names)
            {
                w.WriteStartObject();
                w.WriteString("label", n.Label);
                w.WriteString("upstream", n.Upstream);
                w.WriteBoolean("protected", n.Protected);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private async Task<(HttpStatusCode Status, JsonElement Root)> SendAsync(HttpMethod method, AppConnection caddy, string? json, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            using var client = http.Create(IssuerNetPolicy.For(true, settings is null ? null : await settings.GetAsync(ct)));
            client.Timeout = Timeout.InfiniteTimeSpan;          // the limit is ours, above
            using var request = new HttpRequestMessage(method, caddy.Base.TrimEnd('/') + Path);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", caddy.Key);
            request.Headers.Accept.ParseAdd("application/json");
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.Content.Headers.ContentLength > MaxBytes) throw new CaddySetupException(SetupCodes.BadAnswer);
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int n;
            while ((n = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                if (ms.Length + n > MaxBytes) throw new CaddySetupException(SetupCodes.BadAnswer);
                ms.Write(buffer, 0, n);
            }
            if (ms.Length == 0) return (response.StatusCode, default);
            try { return (response.StatusCode, JsonDocument.Parse(ms.ToArray()).RootElement.Clone()); }
            catch (JsonException) { if ((int)response.StatusCode is >= 200 and < 300) throw new CaddySetupException(SetupCodes.BadAnswer); return (response.StatusCode, default); }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new CaddySetupException(SetupCodes.Unreachable);
        }
    }
}
