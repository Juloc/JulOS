using System.Text;
using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The address of the sign-in centre, the <c>iss</c> of every token and the base of the addresses in the discovery document. It stands in the installation's settings (<see cref="Key"/>, OPS-03), NEVER in the Host header of a request
/// (any sender can set that; a forged issuer would follow). It stays the address the OLD JulOS had: every connected app knows the centre by it, and a different address would break them all (the import carries the setting). Without it the centre is off.
/// </summary>
public sealed class IssuerSettings(NpgsqlDataSource db)
{
    public const string Key = "oidc.issuer";

    /// <summary>The rule of the setting (an address as <see cref="IssuerRules.CheckIssuer"/> wants it, stored in its checked form).</summary>
    public static SettingRule Rule => new(Key, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && IssuerRules.CheckIssuer(v.GetString()) is { Issuer: { } issuer } ? Quote(issuer) : null);

    private static string Quote(string text)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) w.WriteStringValue(text);          // no reflection JSON
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The valid address, or null (not set, or not valid).</summary>
    public async Task<string?> GetAsync(CancellationToken ct = default)
    {
        var raw = await db.ScalarAsync<string>("select value::text from instance_settings where key = $1", ct, Key);
        if (raw is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.String && IssuerRules.CheckIssuer(doc.RootElement.GetString()) is { Issuer: { } issuer } ? issuer : null;
        }
        catch (JsonException) { return null; }
    }
}
