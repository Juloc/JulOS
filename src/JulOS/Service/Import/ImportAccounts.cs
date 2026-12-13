using Base.Accounts;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// The operation "import the accounts of a restored old JulOS" (step 3a of docs/ON-BASE.md). It is run by the command <c>import-accounts</c> (<see cref="ImportCommand"/>), not by a person at a page, so it has no
/// caller and no permission: the person who may run it is the one who may start the container. It reads and plans first, writes nothing before every check passed, then writes in ONE transaction, and the check that the counts add up is made in that transaction too.
/// </summary>
/// <param name="target">The new JulOS database (the write data source of the app).</param>
/// <param name="targetConnection">Its connection string, only to refuse a staging copy that is the same database.</param>
/// <param name="newKey">The secret box of the NEW key (the file <c>secret.key</c> of the app's data folder): the authenticator secrets are sealed with it.</param>
public sealed class ImportAccounts(NpgsqlDataSource target, string targetConnection, SecretBox newKey)
{
    /// <summary>A test sets this to throw in the middle of the write.</summary>
    public Action<string>? AfterStep { get; init; }

    /// <summary>A test changes the report of the write here (a count that does not add up) to prove that the check takes the write back; null in the app.</summary>
    public Func<ImportReport, ImportReport>? ChangeReport { get; init; }

    /// <summary>The rules of the new JulOS's settings (the same list the host registers): every carried value goes through them. A test may give its own.</summary>
    public SettingRules Rules { get; init; } = SettingsMap.RulesOf(JulOSHost.Options);

    /// <param name="stagingConnection">The restored backup of the old JulOS (a database of its own that nobody uses).</param>
    /// <param name="oldKeyFile">The <c>secret.key</c> of the old JulOS the backup came from.</param>
    public async Task<ImportReport> RunAsync(string stagingConnection, string oldKeyFile, CancellationToken ct = default)
    {
        var oldKey = ReadOldKey(oldKeyFile);
        var old = await OldJulOS.ReadAsync(stagingConnection, targetConnection, ct);
        var plan = AccountPlanner.Make(old, oldKey, newKey, Rules);          // a wrong key, no owner, nobody to carry: stops here, nothing written

        await Migrate(ct);
        // the counts are checked INSIDE the transaction: a count that does not add up takes everything back, so "nothing was written" is true when the command says it
        var report = await target.InTransactionAsync(async (conn, tx) =>
        {
            var written = await new AccountWriter(newKey, AfterStep).WriteAsync(conn, tx, old, plan, ct);
            if (ChangeReport is not null) written = ChangeReport(written);
            if (written.Counts.FirstOrDefault(c => !c.Matches) is { } bad) throw new ImportException($"{bad.Table}: old {bad.Old}, new {bad.New}, left out {bad.Skipped}: the counts do not add up.");
            return written;
        }, ct);
        return report;
    }

    internal static SecretBox ReadOldKey(string file)
    {
        if (!File.Exists(file)) throw new ImportException($"The old key file '{file}' does not exist (the secret.key of the old JulOS, kept with its backup).");
        try { return new SecretBox(File.ReadAllText(file)); }
        catch (InvalidOperationException e) { throw new ImportException("The old key file is not a key: " + e.Message); }
    }

    /// <summary>The same sets in the same order as the start of the app (<c>StartBaseAsync</c>): the base's, then JulOS's own; a database that is already up to date is left as it is.</summary>
    private async Task Migrate(CancellationToken ct)
    {
        var options = JulOSHost.Options;
        await new Migrator(target, [AccountsModule.Migrations, BaseApp.Migrations, .. options.Migrations], options.MigrationTable).RunAsync(ct);
    }
}
