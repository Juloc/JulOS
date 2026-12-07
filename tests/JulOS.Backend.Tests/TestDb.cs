using JulOS.Backend.Data;
using Npgsql;

namespace JulOS.Backend.Tests;

/// <summary>Eigenes Schema pro Test in der Datenbank der Test-Instanz (JULOS_TEST_DB, siehe deploy/dev). Ohne sie werden Datenbank-Tests uebersprungen.</summary>
internal sealed class TestDb : IAsyncDisposable
{
    public static string? Admin => Environment.GetEnvironmentVariable("JULOS_TEST_DB");

    /// <summary>
    /// So viele Datenbank-Tests laufen gleichzeitig. Jeder hat sein Schema und einen eigenen Pool; alle teilen sich die Verbindungen des einen Datenbankservers (Standard 100). Ohne Grenze
    /// lagen die Spitzen auf dem Entwicklungsrechner bei 57 Verbindungen, und auf dem langsameren CI-Lauf ueberschritten sie 100: 31 Tests scheiterten dort mit "53300: sorry, too many
    /// clients already" (Lauf 46239606800), ein Fehler der Umgebung, nicht des Servers. Fuenf Tests gleichzeitig, jeder mit zwei Pools (der Test und der Server in ihm) zu je hoechstens 8 Verbindungen, bleiben unter 100, auch mit den kurzen
    /// Verwaltungsverbindungen zum Anlegen und Loeschen der Schemas.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(5);
    private bool _holdsGate;

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    public NpgsqlDataSource Data { get; private set; } = null!;
    public string ConnectionString { get; private set; } = "";

    /// <param name="migrate">false: leeres Schema ohne Migrationen (fuer Tests, die einen alten Stand selbst aufbauen)</param>
    public static async Task<TestDb> CreateAsync(bool migrate = true)
    {
        Assert.SkipWhen(Admin is null, "JULOS_TEST_DB nicht gesetzt (deploy/dev/test.sh benutzen)");
        await Gate.WaitAsync(TestContext.Current.CancellationToken);
        var t = new TestDb { _holdsGate = true };
        try
        {
            await using (var admin = NpgsqlDataSource.Create(Admin!))
            await using (var cmd = admin.CreateCommand($"create schema {t._schema}"))
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            t.ConnectionString = new NpgsqlConnectionStringBuilder(Admin!) { SearchPath = t._schema, PersistSecurityInfo = true, ApplicationName = t._schema, MaxPoolSize = 8, ConnectionIdleLifetime = 15 }.ConnectionString;   // kleine, kurzlebige Pools: viele Tests nebeneinander sollen die 100 Verbindungen der Test-Datenbank nicht aufbrauchen
            t.Data = NpgsqlDataSource.Create(t.ConnectionString);
            if (migrate) await new Migrator(t.Data).RunAsync(TestContext.Current.CancellationToken);

        }
        catch { Gate.Release(); throw; }
        return t;
    }

    public async Task ExecAsync(string sql, params object?[] args)
    {
        await using var cmd = Data.Cmd(sql, args);
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public async Task<T> ScalarAsync<T>(string sql, params object?[] args)
    {
        await using var cmd = Data.Cmd(sql, args);
        return (T)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Data.DisposeAsync();
            await using var admin = NpgsqlDataSource.Create(Admin!);
            await using var cmd = admin.CreateCommand($"drop schema {_schema} cascade");
            await cmd.ExecuteNonQueryAsync();
        }
        finally { if (_holdsGate) { _holdsGate = false; Gate.Release(); } }
    }
}

internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}
