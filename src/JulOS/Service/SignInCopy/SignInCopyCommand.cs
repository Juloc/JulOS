using Base.Accounts;
using Base.Data;
using Base.Web;
using Npgsql;

namespace JulOS.SignInCopy;

/// <summary>
/// The command <c>signin-copy</c> of the container (docs/SIGNIN-SERVICE.md, step 2, decision 131):
/// <code>
///   dotnet JulOS.dll signin-copy --to "CONNECTION" [--replace]
///   dotnet JulOS.dll signin-copy --to-file FILE [--replace]
///   dotnet JulOS.dll signin-copy --to "CONNECTION" --reverse
/// </code>
/// Copies the sign-in tables of JulOS's database (<c>BASE_DB</c>, as every command of the container) into the sign-in service's database <c>--to</c> (<c>--to-file</c> reads the connection from a file, so a process list does not show it): the six scripts of the
/// set <c>signin</c>, the accounts of the base that signing in needs, and the settings the service reads (<see cref="CopyPlan"/>). The service's database must have been started once (it makes its own tables) and must hold no person unless <c>--replace</c> is
/// given. <c>--reverse</c> is the way back: the tables of the service (<c>--to</c> still names the service's database) are written into JulOS by primary key; it deletes nothing, writes no instance setting, and takes no <c>--replace</c> (see
/// <see cref="SignInCopier"/>). Stop the program that writes into the target while it runs; the source may run (it is read in one snapshot).
/// <para>
/// Prints per table the rows and the SHA-256 of the ordered rows on both sides, and <c>signin-copy: ok</c> (exit 0) only when every table agrees and every sealed value opens with the key of this server (<c>BASE_SECRET_KEY</c> or the key file in
/// <c>BASE_DATA</c>); a server without a key copies nothing (<c>no_key</c>, no flag around it); the key is never printed and never copied (the service gets it by the same setting, docs/SIGNIN-SERVICE.md). Anything else: <c>signin-copy: nothing was changed</c> with a code (exit 1); a wrong call exits 2.
/// </para>
/// </summary>
public static class SignInCopyCommand
{
    public const string Name = "signin-copy";
    public const int ExitDone = 0, ExitRefused = 1, ExitWrongCall = 2;
    private const string Usage = "usage: dotnet JulOS.dll signin-copy (--to CONNECTION | --to-file FILE) [--replace | --reverse]";

    /// <param name="env">Reads a setting; a parameter so a test does not change the environment of the whole process.</param>
    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error)
    {
        string? to = null, toFile = null;
        bool replace = false, reverse = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--to" && i + 1 < args.Length && to is null) to = args[++i];
            else if (args[i] == "--to-file" && i + 1 < args.Length && toFile is null) toFile = args[++i];
            else if (args[i] == "--replace" && !replace) replace = true;
            else if (args[i] == "--reverse" && !reverse) reverse = true;
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return ExitWrongCall; }
        }
        if (reverse && replace) { await error.WriteLineAsync("--replace does not go with --reverse: the way back never deletes\n" + Usage); return ExitWrongCall; }
        if ((to is null) == (toFile is null) || string.IsNullOrWhiteSpace(to ?? toFile)) { await error.WriteLineAsync(Usage); return ExitWrongCall; }

        try
        {
            if (toFile is not null)
            {
                if (!File.Exists(toFile)) { await error.WriteLineAsync("signin-copy: nothing was changed: to_file"); return ExitRefused; }
                to = (await File.ReadAllTextAsync(toFile)).Trim();
            }
            // the key of this server, only to OPEN the sealed values that were copied; it never makes a key. No key, no copy: a copy that cannot look at its sealed values is not allowed, and there is no way around it
            var key = Backup.BackupCommand.CurrentKey(env, env("BASE_DATA") ?? "data");
            if (key is null) { await error.WriteLineAsync("signin-copy: nothing was changed: no_key"); return ExitRefused; }
            var box = new SecretBox(key);
            var local = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var mine = Database.Create(local, env("BASE_DB_PASSWORD_FILE"));
            await using var other = NpgsqlDataSource.Create(to!);

            var report = reverse
                ? await SignInCopier.RunAsync(other, mine, replace, reverse: true, box)
                : await SignInCopier.RunAsync(mine, other, replace, reverse: false, box);

            foreach (var check in report.Checks)
                await output.WriteLineAsync($"{check.Table,-22} source {check.SourceRows,7} rows sha256 {check.SourceHash}   target {check.TargetRows,7} rows sha256 {check.TargetHash}   {(check.Same ? "same" : "DIFFERENT")}");
            if (reverse)
                foreach (var check in report.Checks) await output.WriteLineAsync($"{check.Table,-22} only in JulOS {check.OnlyInTarget,7} rows (kept)");
            if (report.Refusal is { } refusal) { await error.WriteLineAsync("signin-copy: nothing was changed: " + refusal); return ExitRefused; }
            await output.WriteLineAsync($"sealed values: {report.Sealed.Total} looked at, {report.Sealed.Unreadable} do not open with this server's key");
            if (!report.Ok)
            {
                await error.WriteLineAsync("signin-copy: nothing was changed: " + (report.Checks.Any(c => !c.Same) ? "tables_differ:" + string.Join(",", report.Checks.Where(c => !c.Same).Select(c => c.Table)) : "sealed_unreadable"));
                return ExitRefused;
            }
            if (report.OutsidePeople > 0 || report.OutsideConnections > 0)
                await output.WriteLineAsync($"note: {report.OutsidePeople} person(s) of JulOS sign in through an outside provider and {report.OutsideConnections} connection(s) to one are held; the sign-in service does not serve the outside sign-in door, so those people cannot sign in there (docs/SIGNIN-SERVICE.md)");
            await output.WriteLineAsync($"signin-copy: ok ({report.Checks.Count} tables, {report.Checks.Sum(c => c.TargetRows)} rows, {(reverse ? "back into JulOS" : "into the sign-in service")})");
            return ExitDone;
        }
        catch (CopyFailure failure)
        {
            // of the database only its SQLSTATE and the table: its message and detail may hold a value of a row
            await error.WriteLineAsync("signin-copy: nothing was changed: " + failure.Code);
            return ExitRefused;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // never the text of an exception that may name a host or carry a part of a connection: its kind, and of the database (a refused sign-in to it) the SQLSTATE
            await error.WriteLineAsync("signin-copy: nothing was changed: " + (ex is PostgresException pg ? "database:" + pg.SqlState : ex.GetType().Name));
            return ExitRefused;
        }
    }
}
