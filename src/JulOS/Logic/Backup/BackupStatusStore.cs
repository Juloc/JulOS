using Base.Data;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The status table (010_backup.sql): one row of the installation, written by the runs of the backup and read by the page of the owner. A failure is a CODE (<c>backup.err.&lt;code&gt;</c> has its text) and a short detail for the owner; no value, no key.
/// The rows belong to the installation, not to a person (decision 70).
/// </summary>
public sealed class BackupStatusStore(NpgsqlDataSource db)
{
    public const string ReadSql = """
        select last_at, last_file, last_bytes, last_sha256, last_ok, last_error, last_detail, copy_at, copy_target, copy_ok, copy_error, copy_detail, restore_at, restore_ok, restore_rows, restore_error, restore_detail
        from backup_status
        """;

    public static BackupStatusRow Read(NpgsqlDataReader r) => new(
        r.IsDBNull(0) ? null : r.Time(0), r.TextOrNull(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.GetBoolean(4), r.TextOrNull(5), r.TextOrNull(6),
        r.IsDBNull(7) ? null : r.Time(7), r.TextOrNull(8), r.IsDBNull(9) ? null : r.GetBoolean(9), r.TextOrNull(10), r.TextOrNull(11),
        r.IsDBNull(12) ? null : r.Time(12), r.IsDBNull(13) ? null : r.GetBoolean(13), r.IsDBNull(14) ? null : r.GetInt64(14), r.TextOrNull(15), r.TextOrNull(16));

    public async Task<BackupStatusRow> GetAsync(CancellationToken ct = default) => (await db.QueryAsync(ReadSql, Read, ct)).FirstOrDefault() ?? BackupStatusRow.Empty;

    private static string Cut(string? text, int max = 300) => text is null ? "" : text.Length <= max ? text : text[..max];

    /// <summary>The daily backup ended well. The error of the run before is gone.</summary>
    public Task BackupOkAsync(DateTimeOffset at, string file, long bytes, string sha256, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into backup_status (id, last_at, last_file, last_bytes, last_sha256, last_ok, last_error, last_detail) values (true, $1, $2, $3, $4, true, null, null)
            on conflict (id) do update set last_at = $1, last_file = $2, last_bytes = $3, last_sha256 = $4, last_ok = true, last_error = null, last_detail = null
            """, ct, at, file, bytes, sha256);

    /// <summary>The daily backup failed: the time and file of the last good one stay.</summary>
    public Task BackupFailedAsync(string code, string? detail, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into backup_status (id, last_ok, last_error, last_detail) values (true, false, $1, $2)
            on conflict (id) do update set last_ok = false, last_error = $1, last_detail = $2
            """, ct, code, detail is null ? null : Cut(detail));

    public Task CopyOkAsync(DateTimeOffset at, string target, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into backup_status (id, copy_at, copy_target, copy_ok, copy_error, copy_detail) values (true, $1, $2, true, null, null)
            on conflict (id) do update set copy_at = $1, copy_target = $2, copy_ok = true, copy_error = null, copy_detail = null
            """, ct, at, target);

    /// <summary>The second target failed: the time of the last good copy stays.</summary>
    public Task CopyFailedAsync(string target, string code, string? detail, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into backup_status (id, copy_target, copy_ok, copy_error, copy_detail) values (true, $1, false, $2, $3)
            on conflict (id) do update set copy_target = $1, copy_ok = false, copy_error = $2, copy_detail = $3
            """, ct, target, code, detail is null ? null : Cut(detail));

    public Task RestoreTestAsync(DateTimeOffset at, bool ok, long? rows, string? code, string? detail, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into backup_status (id, restore_at, restore_ok, restore_rows, restore_error, restore_detail) values (true, $1, $2, $3, $4, $5)
            on conflict (id) do update set restore_at = $1, restore_ok = $2, restore_rows = $3, restore_error = $4, restore_detail = $5
            """, ct, at, ok, rows, code, detail is null ? null : Cut(detail));
}
