using Base.Accounts;
using Base.Data;
using Base.Web;

namespace JulOS.Import;

/// <summary>
/// The command <c>import-connections</c> of the container: <c>dotnet JulOS.dll import-connections (--staging-file FILE | --staging CONN) --old-key FILE --app ID</c>. It copies the saved connections of the restored old JulOS into the vault of the Remote app
/// (<c>ID</c> is its row in <c>connected_apps</c>); the old copy is only read. Settings come as for <c>import-accounts</c>. Prints four counts and never a name, an address or a password; exit 0, 1 (nothing written) or 2 (wrong call).
/// </summary>
public static class ImportConnectionsCommand
{
    public const string Name = "import-connections";
    private const string Usage = "usage: dotnet JulOS.dll import-connections (--staging-file FILE | --staging CONNECTION) --old-key FILE --app ID";

    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error)
    {
        string? staging = null, stagingFile = null, oldKey = null, appText = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--staging" && i + 1 < args.Length && staging is null) staging = args[++i];
            else if (args[i] == "--staging-file" && i + 1 < args.Length && stagingFile is null) stagingFile = args[++i];
            else if (args[i] == "--old-key" && i + 1 < args.Length && oldKey is null) oldKey = args[++i];
            else if (args[i] == "--app" && i + 1 < args.Length && appText is null) appText = args[++i];
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return 2; }
        }
        if (oldKey is null || (staging is null) == (stagingFile is null) || !Guid.TryParse(appText, out var app)) { await error.WriteLineAsync(Usage); return 2; }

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
            var r = await new ImportConnections(db, connection, box).RunAsync(staging!, oldKey, app);
            await output.WriteLineAsync($"imported: {r.Imported}");
            await output.WriteLineAsync($"skipped (exists): {r.SkippedExists}");
            await output.WriteLineAsync($"skipped (no person): {r.SkippedNoPerson}");
            await output.WriteLineAsync($"failed decrypt: {r.FailedDecrypt}");
            if (r.SkippedFull > 0) await output.WriteLineAsync($"skipped (vault full): {r.SkippedFull}");
            await output.WriteLineAsync("import-connections: ok");
            return 0;
        }
        catch (Exception e) when (e is ImportException or Npgsql.NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // an Npgsql message can carry a value of a statement: only the type of the failure, never the text, unless it is ours
            await error.WriteLineAsync("import-connections: nothing was written: " + (e is ImportException ? e.Message : e.GetType().Name));
            return 1;
        }
    }
}
