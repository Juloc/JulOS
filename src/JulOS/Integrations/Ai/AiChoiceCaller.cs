using System.Net;
using System.Text.Json;
using JulOS.Hub;

namespace JulOS.Ai;

/// <summary>
/// The order about a person's AI switches to one linked app (base decision 1064), sent by the shared <see cref="AppOrderPost"/>. What the app answers is what counts: a set that gives no answer is failed, never assumed.
/// </summary>
public sealed class AiChoiceCaller(IssuerKeys keys, IssuerHttp http, TimeProvider clock, ILogger<AiChoiceCaller> log)
{
    /// <summary>How long one app has. Settable for tests only.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);

    public async Task<AiAnswer> AskAsync(AiApp app, string issuer, Guid sub, AiPress order, CancellationToken ct)
    {
        var answer = await AppOrderPost.SendAsync(http, issuer, app.Origin, AiPaths.AppChoicePath, app.AllowPrivate,
            async () => IssuerTokens.CreateAiChoice(new AiChoiceClaims(issuer, app.ClientId, sub.ToString(), clock.GetUtcNow(), IssuerRules.NewJti(), order.Enabled, order.Tools), await keys.ActiveAsync(app.Alg, ct)),
            Timeout, AiPaths.AnswerCap, ct);
        var seen = answer.Status switch
        {
            HttpStatusCode.OK => Read(answer.Body) ?? AiAnswer.Silent,
            HttpStatusCode.NotFound => Code(answer.Body) == "hub.no_person" ? AiAnswer.Never : AiAnswer.Old,
            _ => AiAnswer.Silent,
        };
        if (seen.Sight != AiSight.Ok) log.LogWarning("The order about the AI switches did not reach {App} ({Why})", app.Name, answer.Why);
        return seen;
    }

    private static AiAnswer? Read(byte[]? body)
    {
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || Flag(o, "ai") is not { } ai || Flag(o, "linked") is not { } linked || Flag(o, "enabled") is not { } enabled || !o.TryGetProperty("tools", out var t)) return null;
            if (t.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null)) return null;
            return new AiAnswer(AiSight.Ok, ai, linked, enabled, t.ValueKind == JsonValueKind.Null ? null : t.GetBoolean());
        }
        catch (JsonException) { return null; }
    }

    private static bool? Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static string? Code(byte[]? body)
    {
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
