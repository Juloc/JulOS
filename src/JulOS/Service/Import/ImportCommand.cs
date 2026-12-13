using Base.Accounts;
using Base.Data;
using Base.Web;

namespace JulOS.Import;

/// <summary>
/// The command <c>import-accounts</c> of the container: <c>dotnet JulOS.dll import-accounts --staging-file FILE --old-key FILE</c> (or <c>--staging "connection string"</c>, which a process list shows: prefer the file).
/// The new JulOS database comes from the settings the app itself reads (<c>BASE_DB</c>, <c>BASE_DB_PASSWORD_FILE</c>, <c>BASE_DATA</c>, OPS-03); nothing else is read from outside. Prints the counts per table and ends
/// with <c>import: ok</c> (exit 0), or says why nothing was written (exit 1; 2 for a wrong call).
/// </summary>
public static class ImportCommand
{
    public const string Name = "import-accounts";
    private const string Usage = "usage: dotnet JulOS.dll import-accounts (--staging-file FILE | --staging CONNECTION) --old-key FILE";

    /// <param name="env">Reads a setting; a parameter so a test does not change the environment of the whole process.</param>
    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error)
    {
        string? staging = null, stagingFile = null, oldKey = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--staging" && i + 1 < args.Length && staging is null) staging = args[++i];
            else if (args[i] == "--staging-file" && i + 1 < args.Length && stagingFile is null) stagingFile = args[++i];
            else if (args[i] == "--old-key" && i + 1 < args.Length && oldKey is null) oldKey = args[++i];
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return 2; }
        }
        if (oldKey is null || (staging is null) == (stagingFile is null)) { await error.WriteLineAsync(Usage); return 2; }

        try
        {
            if (stagingFile is not null)
            {
                if (!File.Exists(stagingFile)) throw new ImportException($"The staging file '{stagingFile}' does not exist.");
                staging = (await File.ReadAllTextAsync(stagingFile)).Trim();
            }
            var connection = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var db = Database.Create(connection, env("BASE_DB_PASSWORD_FILE"));
            var box = new SecretBox(SecretBox.ResolveKey(env("BASE_SECRET_KEY"), env("BASE_DATA") ?? "data"));
            var report = await new ImportAccounts(db, connection, box).RunAsync(staging!, oldKey);
            await PrintAsync(report, output);
            return 0;
        }
        catch (ImportException e)
        {
            await error.WriteLineAsync("import: nothing was written: " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("import: nothing was written: " + e.Message);
            return 1;
        }
    }

    private static async Task PrintAsync(ImportReport report, TextWriter output)
    {
        await output.WriteLineAsync("| table | old | new | left out |");
        await output.WriteLineAsync("|---|---|---|---|");
        foreach (var c in report.Counts) await output.WriteLineAsync($"| {c.Table} | {c.Old} | {c.New} | {c.Skipped} |");
        await output.WriteLineAsync("history events carried: " + (report.HistoryEvents.Count == 0 ? "none" : string.Join(", ", report.HistoryEvents)));
        foreach (var n in report.Notes) await output.WriteLineAsync("note: " + n);
        await output.WriteLineAsync("import: ok (every count adds up, one transaction)");
    }
}
