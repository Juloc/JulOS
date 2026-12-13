using Base.Core;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>The refusals the backup shares. Each code has a text in both languages (I18N-02): <c>err.backup.&lt;code&gt;</c>, a field's <c>form.error.backup.&lt;code&gt;</c>.</summary>
internal static class BackupErrors
{
    public static readonly Error OwnerOnly = CentreErrors.OwnerOnly;
    public static readonly Error NoPending = Error.Conflict("backup.no_pending", "No new recovery key waits for its confirmation.");
    public static readonly Error PendingChanged = Error.Conflict("backup.pending_changed", "A newer recovery key replaced the one you were shown.");
    public static readonly Error KeyLeft = Error.Conflict("backup.key_left", "The old second target could not be reached: the plain copy of the key may still lie there.");
    public static readonly Error NoSecretKey = Error.Conflict("backup.no_key", "The server has no secret key to wrap.");

    /// <summary>The run of a backup that failed, by its code (<see cref="BackupOutcome.Code"/>): the text says what to do, the detail stays in the status.</summary>
    public static Error Failed(string? code) => Error.Conflict("backup." + (code ?? "failed"), "The backup did not succeed.");

    public static Error Field(string field, string code) => CentreErrors.Field(field, "backup." + code);

    /// <summary>Whether the caller is the owner of the centre, for a service that has no connection of the framework (an execute service), in one statement.</summary>
    public static async Task<bool> IsOwnerAsync(Npgsql.NpgsqlDataSource db, Guid userId, CancellationToken ct) =>
        await Base.Data.Db.ScalarAsync<bool>(db, JulOS.Store.StoreErrors.IsOwnerSql, ct, userId);
}
