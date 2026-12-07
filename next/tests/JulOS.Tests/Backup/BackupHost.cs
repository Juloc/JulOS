using Base.Accounts;
using Base.Data;
using JulOS.Backup;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JulOS.Tests.Backup;

/// <summary>
/// The centre in memory (the imported made-up install: a person with a sealed authenticator secret, a signing key) with its own backup folder and data folder in the temp folder, a vault value sealed with the key,
/// and helpers to make a second, empty database (a schema of its own) the way a new server starts. Nobody here is real; every secret is throwaway (SEC-06).
/// </summary>
internal sealed class BackupHost : IAsyncDisposable
{
    public IssuerHost Host { get; private set; } = null!;
    public string Dir { get; private set; } = "";
    public string DataDir { get; private set; } = "";
    public BackupPaths Paths => new(Dir, DataDir);
    private readonly List<string> _schemas = [];

    public NpgsqlDataSource Data => Host.Data;
    public BackupRunner Runner => Host.Kit.App.Services.GetRequiredService<BackupRunner>();
    public BackupSettings Settings => Host.Kit.App.Services.GetRequiredService<BackupSettings>();
    public BackupStatusStore Status => Host.Kit.App.Services.GetRequiredService<BackupStatusStore>();
    public RecoveryStore Recovery => Host.Kit.App.Services.GetRequiredService<RecoveryStore>();
    public static SecretBox Box => new(AppKit.Key);

    public static async Task<BackupHost> StartAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "julos-backup-" + Guid.NewGuid().ToString("N"));
        var b = new BackupHost { Dir = Path.Combine(root, "backup"), DataDir = Path.Combine(root, "data") };
        Directory.CreateDirectory(b.Dir);
        Directory.CreateDirectory(b.DataDir);
        var paths = b.Paths;
        b.Host = await IssuerHost.StartAsync(more: s => s.AddSingleton(paths));
        // one vault value sealed with the key of the test (the id of the row is its owner, as the vault seals it)
        var id = Guid.NewGuid();
        var app = Guid.NewGuid();
        await b.Host.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://a.example.com', 'An app', 'https://a.example.com/connect/back', $2, 'hash', now(), 'app', $3)", CancellationToken.None,
            app, new[] { "vault" }, OldInstall.IssuerAddress);
        await b.Host.Data.ExecAsync("insert into vault_entries (id, app_id, user_id, key, version, value, size, updated_at) values ($1, $2, $3, 'k', 1, $4, 5, now())", CancellationToken.None,
            id, app, OldInstall.MemberId, Box.Encrypt("vault-value", id));
        return b;
    }

    /// <summary>A made-up database of its own for a restore: a schema that is empty (the migrations are run by the restore).</summary>
    public async Task<(string Connection, NpgsqlDataSource Data, string Schema)> NewDatabaseAsync()
    {
        var schema = "r_" + Guid.NewGuid().ToString("N");
        await using (var admin = NpgsqlDataSource.Create(AppKit.Database())) await using (var cmd = admin.CreateCommand($"create schema {schema}")) await cmd.ExecuteNonQueryAsync();
        _schemas.Add(schema);
        var connection = new NpgsqlConnectionStringBuilder(AppKit.Database()) { SearchPath = schema }.ConnectionString;
        return (connection, NpgsqlDataSource.Create(connection), schema);
    }

    public async Task<BackupOutcome> BackupAsync()
    {
        var outcome = await Runner.RunAsync();
        Assert.True(outcome.Ok, outcome.Code + " " + outcome.Detail);
        return outcome;
    }

    public string DumpPath(BackupOutcome o) => Path.Combine(Dir, o.File!);

    public static async Task<long> CountAsync(NpgsqlDataSource data, string table)
    {
        await using var cmd = data.CreateCommand($"select count(*) from {table}");
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    public static async Task<bool> HasTableAsync(NpgsqlDataSource data, string table)
    {
        await using var cmd = data.CreateCommand("select to_regclass($1) is not null");
        cmd.Parameters.AddWithValue(table);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(AppKit.Database());
        foreach (var s in _schemas) { await using var cmd = admin.CreateCommand($"drop schema if exists {s} cascade"); await cmd.ExecuteNonQueryAsync(); }
        try { Directory.Delete(Path.GetDirectoryName(Dir)!, true); } catch (IOException) { }
    }
}
