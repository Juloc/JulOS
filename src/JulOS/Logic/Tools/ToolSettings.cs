using System.Text;
using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace JulOS.Tools;

/// <summary>
/// The address of the AI app, the setting <see cref="AiKey"/> (OPS-03, an origin): only the connect key of THAT app opens the door of the statements (the old JulOS checked that the key's app link was the AI app's own; before that any app that held the scope could ask
/// for a statement in the name of any person). Not set: the door answers 401 to everybody. The owner of the centre sets it (<c>SetToolAiOrigin</c>).
/// </summary>
public sealed class ToolSettings(NpgsqlDataSource db)
{
    public const string AiKey = "tools.ai_origin";

    public static SettingRule Rule => new(AiKey, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && ToolRules.OriginOf(v.GetString()) is { } origin && origin == v.GetString() ? Quote(origin) : null);

    internal static string Quote(string text)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) w.WriteStringValue(text);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The address of the AI app as it was stored (an origin), or null.</summary>
    public async Task<string?> AiOriginAsync(CancellationToken ct = default)
    {
        var raw = await db.ScalarAsync<string>("select value::text from instance_settings where key = $1", ct, AiKey);
        if (raw is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.String && ToolRules.OriginOf(doc.RootElement.GetString()) is { } origin ? origin : null;
        }
        catch (JsonException) { return null; }
    }
}
