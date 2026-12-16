using Base.Accounts;
using Base.Data;
using Base.Web;

namespace JulOS.Setup;

/// <summary>
/// The command <c>setup-key</c> of the container: <c>dotnet JulOS.dll setup-key --app caddy --key-file FILE --origin URL --inner URL</c>. It reads the key the start package made for Caddy's one-time setup door from a file (a mounted secret, never an argument:
/// a command line is visible to every process), seals it (<see cref="StoreSetupKey"/>) and prints nothing but <c>setup-key: ok</c> (exit 0); a refusal goes to the error output with a stable code (exit 1: among them <c>already_set_up</c> once any account exists),
/// a wrong call exits with 2. The caller deletes the file afterwards. Settings come as for <c>install-code</c>.
/// </summary>
public static class SetupKeyCommand
{
    public const string Name = "setup-key";
    private const string Usage = "usage: dotnet JulOS.dll setup-key --app caddy --key-file FILE --origin URL --inner URL";

    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error)
    {
        string? app = null, file = null, origin = null, inner = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--app" && i + 1 < args.Length && app is null) app = args[++i];
            else if (args[i] == "--key-file" && i + 1 < args.Length && file is null) file = args[++i];
            else if (args[i] == "--origin" && i + 1 < args.Length && origin is null) origin = args[++i];
            else if (args[i] == "--inner" && i + 1 < args.Length && inner is null) inner = args[++i];
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return 2; }
        }
        if (string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(inner)) { await error.WriteLineAsync(Usage); return 2; }

        try
        {
            string key;
            try { key = (await File.ReadAllTextAsync(file.Trim())).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await error.WriteLineAsync("setup-key: nothing was made: key_file"); return 1; }
            var connection = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var db = Database.Create(connection, env("BASE_DB_PASSWORD_FILE"));
            var box = new SecretBox(SecretBox.ResolveKey(env("BASE_SECRET_KEY"), env("BASE_DATA") ?? "data"));
            var store = new AppConnectionStore(db, box, TimeProvider.System);
            var result = await new StoreSetupKey(db, store, new AuditStore(db, TimeProvider.System)).RunAsync(app.Trim(), key, origin.Trim(), inner.Trim());
            if (result.Error is { } e2) { await error.WriteLineAsync($"setup-key: nothing was made: {e2.Code}"); return 1; }
            await output.WriteLineAsync("setup-key: ok");
            return 0;
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("setup-key: nothing was made: " + ex.GetType().Name);
            return 1;
        }
    }
}
