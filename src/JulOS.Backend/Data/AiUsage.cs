using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

public sealed record AiUsageRow(DateOnly Day, Guid AppId, string Provider, string Model, int Requests, int Ok, int Failed, int Aborted, long TokensIn, long TokensOut, long Millis);

/// <summary>Der Verbrauch einer Person ueber alle Apps (Tabelle ai_usage_person). Person: die ganze Kennung, nur fuer die Rechnung; angezeigt werden nur die ersten 8 Zeichen.</summary>
public sealed record AiPersonRow(string Person, int Requests, long TokensToday, long TokensMonth, long TokensTotal);

/// <summary>
/// Der Verbrauch der Apps (Tabelle ai_usage): nur Zaehler je Tag (UTC), App, Anbieter und Modell. Kein Text einer Anfrage oder Antwort kommt je hierher. Die Budgets rechnen mit
/// Tag und Monat in UTC.
/// </summary>
public sealed class AiUsageStore(NpgsqlDataSource db, TimeProvider time)
{
    private DateOnly _pruned;
    private const int KeepDays = 400;

    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    /// <summary>Verbucht eine Anfrage. result: ok, failed oder aborted.</summary>
    public async Task RecordAsync(Guid app, string provider, string model, string result, long tokensIn, long tokensOut, long millis, string? person = null, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd(@"insert into ai_usage (day, app_id, provider, model, requests, ok, failed, aborted, tokens_in, tokens_out, millis)
            values ($1, $2, $3, $4, 1, $5, $6, $7, $8, $9, $10)
            on conflict (day, app_id, provider, model) do update set requests = ai_usage.requests + 1, ok = ai_usage.ok + excluded.ok, failed = ai_usage.failed + excluded.failed,
              aborted = ai_usage.aborted + excluded.aborted, tokens_in = ai_usage.tokens_in + excluded.tokens_in, tokens_out = ai_usage.tokens_out + excluded.tokens_out, millis = ai_usage.millis + excluded.millis",
            Today, app, provider, model.Length > 100 ? model[..100] : model, result == "ok" ? 1 : 0, result == "failed" ? 1 : 0, result == "aborted" ? 1 : 0, Math.Max(0, tokensIn), Math.Max(0, tokensOut), Math.Max(0, millis));
        await cmd.ExecuteNonQueryAsync(ct);
        if (person is not null)
        {
            // Die Kennung steht nur in diesem Zaehler (nie im Log, nie im Verlauf, nie beim Anbieter)
            await using var p = db.Cmd(@"insert into ai_usage_person (day, person, app_id, provider, model, requests, tokens_in, tokens_out) values ($1, $2, $3, $4, $5, 1, $6, $7)
                on conflict (day, person, app_id, provider, model) do update set requests = ai_usage_person.requests + 1, tokens_in = ai_usage_person.tokens_in + excluded.tokens_in, tokens_out = ai_usage_person.tokens_out + excluded.tokens_out",
                Today, person, app, provider, model.Length > 100 ? model[..100] : model, Math.Max(0, tokensIn), Math.Max(0, tokensOut));
            await p.ExecuteNonQueryAsync(ct);
        }
        if (_pruned != Today)
        {
            _pruned = Today;
            await using var prune = db.Cmd("delete from ai_usage where day < $1", Today.AddDays(-KeepDays));
            await prune.ExecuteNonQueryAsync(ct);
            await using var prunePerson = db.Cmd("delete from ai_usage_person where day < $1", Today.AddDays(-KeepDays));
            await prunePerson.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>Wo eine Person steht: Verbrauch heute und in diesem Monat ueber alle Apps, mit den Grenzen je Person (null: keine).</summary>
    public async Task<AiBudget> PersonBudgetAsync(string person, long? dayLimit, long? monthLimit, CancellationToken ct = default)
    {
        var today = Today;
        await using var cmd = db.Cmd("select coalesce(sum(tokens_in + tokens_out) filter (where day = $2), 0), coalesce(sum(tokens_in + tokens_out), 0) from ai_usage_person where person = $1 and day >= $3 and day <= $2",
            person, today, new DateOnly(today.Year, today.Month, 1));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new AiBudget(r.GetInt64(0), dayLimit, r.GetInt64(1), monthLimit);
    }

    /// <summary>Die Personen mit Verbrauch in den letzten Tagen, die meisten Tokens im Monat zuerst (hoechstens 50).</summary>
    public async Task<IReadOnlyList<AiPersonRow>> PersonsAsync(int days, CancellationToken ct = default)
    {
        var today = Today;
        await using var cmd = db.Cmd(@"select person, sum(requests), coalesce(sum(tokens_in + tokens_out) filter (where day = $2), 0), coalesce(sum(tokens_in + tokens_out) filter (where day >= $3), 0), sum(tokens_in + tokens_out)
            from ai_usage_person where day > $1 group by person order by 4 desc, 5 desc limit 50", today.AddDays(-Math.Clamp(days, 1, KeepDays)), today, new DateOnly(today.Year, today.Month, 1));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AiPersonRow>();
        while (await r.ReadAsync(ct)) list.Add(new AiPersonRow(r.GetString(0), (int)r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        return list;
    }

    public async Task<AiBudget> BudgetAsync(AiApp app, CancellationToken ct = default)
    {
        var today = Today;
        await using var cmd = db.Cmd("select coalesce(sum(tokens_in + tokens_out) filter (where day = $2), 0), coalesce(sum(tokens_in + tokens_out), 0) from ai_usage where app_id = $1 and day >= $3 and day <= $2",
            app.Id, today, new DateOnly(today.Year, today.Month, 1));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new AiBudget(r.GetInt64(0), app.DailyTokens, r.GetInt64(1), app.MonthlyTokens);
    }

    /// <summary>Die Zeilen der letzten Tage (neueste zuerst), fuer eine App oder alle.</summary>
    public async Task<IReadOnlyList<AiUsageRow>> ListAsync(Guid? app, int days, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select day, app_id, provider, model, requests, ok, failed, aborted, tokens_in, tokens_out, millis from ai_usage where day > $1 and ($2::uuid is null or app_id = $2) order by day desc, app_id, provider, model",
            Today.AddDays(-Math.Clamp(days, 1, KeepDays)), app);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AiUsageRow>();
        while (await r.ReadAsync(ct)) list.Add(new AiUsageRow(r.GetFieldValue<DateOnly>(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10)));
        return list;
    }
}
