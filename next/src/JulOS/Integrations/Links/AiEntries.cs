using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using JulOS.Hub;
using JulOS.Tools;
using Npgsql;

namespace JulOS.Links;

/// <summary>A failure of a call to the AI app; the text is for the log, never for the page (it holds no key).</summary>
public sealed class AiEntryException(string message) : Exception(message);

/// <summary>
/// The entries the AI app keeps for the apps JulOS links (scope <c>ai</c>; the old <c>AiLinkService</c>, docs/ON-BASE.md step 4): an app that is given the AI gets its own entry there with its own key, limits and the models it may use, and JulOS hands the key over in the answer
/// of the connect (<c>ai: {base, key}</c>). The seam is this interface (a test stands in for the AI app); the real one is <see cref="AiEntriesHttp"/>.
/// </summary>
public interface IAiEntries
{
    /// <summary>The address the apps call the AI app by, when it is connected to JulOS with the right <c>apps.manage</c> (JulOS asked it for that key through the base's connect page, "Another app"); null when it is not.</summary>
    Task<string?> BaseAsync(CancellationToken ct);

    /// <summary>Makes an entry under the first of the names that is free there; gives its id, the key (once) and the address the app calls the AI by.</summary>
    Task<AiEntry> CreateAsync(IEnumerable<string> names, CancellationToken ct);

    Task RenameAsync(Guid id, string name, CancellationToken ct);

    /// <summary>Removes an entry. An entry the AI app does not have any more counts as removed. Throws <see cref="AiEntryException"/> when the AI app was not reached or said no.</summary>
    Task DeleteAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// The AI app over its door <c>/api/system/apps</c> (key of the connect with the right <c>apps.manage</c>, which the base keeps sealed: <see cref="AppConnections"/>), through the guarded client of the centre (<see cref="IssuerHttp"/>: no redirect, no proxy, the address is checked
/// when connecting; the local network is allowed because the owner connected the AI app by hand). The key stands in no log and no history. Which app is THE AI app is the setting <c>tools.ai_origin</c> (decision 23).
/// </summary>
public sealed class AiEntriesHttp(AppConnections connections, ToolSettings settings, IssuerSettings issuer, IssuerHttp http) : IAiEntries
{
    public const string ManageScope = "apps.manage";
    public const long DefaultDaily = 200_000, DefaultMonthly = 2_000_000;
    private static readonly string[] Allowed = ["codex", "openai", "anthropic"];

    private async Task<AppConnection?> ConnectionAsync(CancellationToken ct) =>
        await settings.AiOriginAsync(ct) is { } origin && await connections.GetAsync(origin, ct) is { } c && c.Scopes.Contains(ManageScope) ? c : null;

    public async Task<string?> BaseAsync(CancellationToken ct) => (await ConnectionAsync(ct))?.Base;

    private async Task<(AppConnection C, HttpResponseMessage R)> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        var c = await ConnectionAsync(ct) ?? throw new AiEntryException("The AI app is not connected with the right apps.manage.");
        var iss = await issuer.GetAsync(ct);
        using var client = http.Create(IssuerNetPolicy.For(true, iss));
        client.Timeout = TimeSpan.FromSeconds(10);
        var request = new HttpRequestMessage(method, c.Base + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", c.Key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        try { return (c, await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new AiEntryException("The AI app is not reachable."); }
    }

    private static string Body(string name)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))          // no reflection JSON
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteStartArray("allowed"); foreach (var a in Allowed) w.WriteStringValue(a); w.WriteEndArray();
            w.WriteNumber("dailyTokens", DefaultDaily);
            w.WriteNumber("monthlyTokens", DefaultMonthly);
            w.WriteNumber("ratePerMinute", 30);
            w.WriteBoolean("allowFiles", false);
            w.WriteStartArray("scopes"); w.WriteStringValue("ai"); w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async Task<AiEntry> CreateAsync(IEnumerable<string> names, CancellationToken ct)
    {
        foreach (var name in names)
        {
            var (c, response) = await SendAsync(HttpMethod.Post, "/api/system/apps", Body(name), ct);
            using (response)
            {
                var code = (int)response.StatusCode;
                if (code == 409) continue;          // the name is taken there: the next one
                if (code is 401 or 403) throw new AiEntryException("The AI app refuses the key of JulOS.");
                if (code != 201) throw new AiEntryException($"The AI app refused the entry ({code}).");
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var id = doc.RootElement.TryGetProperty("id", out var i) && i.TryGetGuid(out var g) ? g : throw new AiEntryException("The answer of the AI app is not what was expected.");
                var key = doc.RootElement.TryGetProperty("key", out var k) && k.GetString() is { Length: > 0 } kk ? kk : throw new AiEntryException("The answer of the AI app has no key.");
                return new AiEntry(id, key, c.Base);
            }
        }
        throw new AiEntryException("Every name is taken at the AI app.");
    }

    public async Task RenameAsync(Guid id, string name, CancellationToken ct)
    {
        var (_, response) = await SendAsync(HttpMethod.Put, "/api/system/apps/" + id, Body(name), ct);
        using (response)
            if ((int)response.StatusCode != 204) throw new AiEntryException($"The AI app refused the change ({(int)response.StatusCode}).");
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var (_, response) = await SendAsync(HttpMethod.Delete, "/api/system/apps/" + id, null, ct);
        using (response)
            if ((int)response.StatusCode is not (204 or 404)) throw new AiEntryException($"The AI app refused to remove the entry ({(int)response.StatusCode}).");
    }
}

/// <summary>
/// The entries that could not be removed when a link ended (the AI app was down): kept in <c>ai_entries_pending</c> and tried again by <see cref="AiPendingWorker"/>. A key that is gone at the AI app is of no use to anybody, so a pending entry is a leftover, not a hole.
/// </summary>
public static class AiPending
{
    public static ValueTask<int> AddAsync(SqlTx tx, Guid remoteId, CancellationToken ct) =>
        tx.ExecAsync("insert into ai_entries_pending (remote_id) values ($1) on conflict do nothing", ct, remoteId);

    /// <summary>Tries every pending entry once; what is removed leaves the list. Gives how many are still open.</summary>
    public static async Task<int> RetryAsync(NpgsqlDataSource db, IAiEntries entries, CancellationToken ct)
    {
        var all = await db.QueryAsync("select remote_id from ai_entries_pending order by created_at limit 50", r => r.GetGuid(0), ct);
        var left = 0;
        foreach (var id in all)
        {
            try { await entries.DeleteAsync(id, ct); await db.ExecAsync("delete from ai_entries_pending where remote_id = $1", ct, id); }
            catch (AiEntryException) { left++; }
        }
        return left;
    }
}
