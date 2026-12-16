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
///   dotnet JulOS.dll signin-copy --to "CONNECTION" --reverse --replace
/// </code>
/// Copies the sign-in tables of JulOS's database (<c>BASE_DB</c>, as every command of the container) into the sign-in service's database <c>--to</c> (<c>--to-file</c> reads the connection from a file, so a process list does not show it): the six scripts of the
/// set <c>signin</c>, the accounts of the base that signing in needs, and the settings the service reads (<see cref="CopyPlan"/>). The service's database must have been started once (it makes its own tables) and must hold no person unless <c>--replace</c> is
/// given. <c>--reverse</c> is the way back: the same tables from the service (<c>--to</c> still names the service's database) into JulOS, which holds people, so it needs <c>--replace</c>; people and apps are written over and never deleted there (see
/// <see cref="SignInCopier"/>). Stop the program that writes into the target while it runs; the source may run (it is read in one snapshot).
/// <para>
/// Prints per table the rows and the SHA-256 of the ordered rows on both sides, and <c>signin-copy: ok</c> (exit 0) only when every table agrees and every sealed value opens with the key of this server (<c>BASE_SECRET_KEY</c> or the key file in
/// <c>BASE_DATA</c>); the key is never printed and never copied (the service gets it by the same setting, docs/SIGNIN-SERVICE.md). Anything else: <c>signin-copy: nothing was changed</c> with a code (exit 1); a wrong call exits 2.
/// </para>
/// </summary>
public static class SignInCopyCommand
{
    public const string Name = "signin-copy";
    public const int ExitDone = 0, ExitRefused = 1, ExitWrongCall = 2;
    private const string Usage = "usage: dotnet JulOS.dll signin-copy (--to CONNECTION | --to-file FILE) [--replace] [--reverse]";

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
        if ((to is null) == (toFile is null) || string.IsNullOrWhiteSpace(to ?? toFile)) { await error.WriteLineAsync(Usage); return ExitWrongCall; }

        try
        {
            if (toFile is not null)
            {
                if (!File.Exists(toFile)) { await error.WriteLineAsync("signin-copy: nothing was changed: to_file"); return ExitRefused; }
                to = (await File.ReadAllTextAsync(toFile)).Trim();
            }
            var local = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            if (SameDatabase(local, to!)) { await error.WriteLineAsync("signin-copy: nothing was changed: same_database"); return ExitRefused; }
            await using var mine = Database.Create(local, env("BASE_DB_PASSWORD_FILE"));
            await using var other = NpgsqlDataSource.Create(to!);
            // the key of this server, only to OPEN the sealed values that were copied; it never makes a key (a missing key is said, not made)
            var key = Backup.BackupCommand.CurrentKey(env, env("BASE_DATA") ?? "data");
            var box = key is null ? null : new SecretBox(key);

            var report = reverse
                ? await SignInCopier.RunAsync(other, mine, replace, reverse: true, box)
                : await SignInCopier.RunAsync(mine, other, replace, reverse: false, box);

            foreach (var check in report.Checks)
                await output.WriteLineAsync($"{check.Table,-22} source {check.SourceRows,7} rows sha256 {check.SourceHash}   target {check.TargetRows,7} rows sha256 {check.TargetHash}   {(check.Same ? "same" : "DIFFERENT")}");
            if (report.Refusal is { } refusal) { await error.WriteLineAsync("signin-copy: nothing was changed: " + refusal); return ExitRefused; }
            await output.WriteLineAsync(report.Sealed.Looked
                ? $"sealed values: {report.Sealed.Total} looked at, {report.Sealed.Unreadable} do not open with this server's key"
                : "sealed values: not looked at (this server has no secret key to open them with)");
            if (!report.Ok)
            {
                await error.WriteLineAsync("signin-copy: nothing was changed: " + (report.Checks.Any(c => !c.Same) ? "tables_differ:" + string.Join(",", report.Checks.Where(c => !c.Same).Select(c => c.Table)) : "sealed_unreadable"));
                return ExitRefused;
            }
            await output.WriteLineAsync($"signin-copy: ok ({report.Checks.Count} tables, {report.Checks.Sum(c => c.TargetRows)} rows, {(reverse ? "back into JulOS" : "into the sign-in service")})");
            return ExitDone;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // never the text of an exception that may name a host or carry a part of a connection; of the database only its code and its own message (without the detail, which may hold a value of a row)
            await error.WriteLineAsync("signin-copy: nothing was changed: " + (ex is PostgresException pg ? $"database:{pg.SqlState} {pg.MessageText}" : ex.GetType().Name));
            return ExitRefused;
        }
    }

    /// <summary>Whether two connections name the same database (host, port, name, schema): a copy onto itself would delete what it reads.</summary>
    internal static bool SameDatabase(string a, string b)
    {
        var x = new NpgsqlConnectionStringBuilder(a);
        var y = new NpgsqlConnectionStringBuilder(b);
        return string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase) && x.Port == y.Port && string.Equals(x.Database, y.Database, StringComparison.Ordinal)
            && string.Equals(x.SearchPath ?? "", y.SearchPath ?? "", StringComparison.Ordinal);
    }
}
