using Base.Data;
using Base.Web;

namespace JulOS.Links;

/// <summary>
/// The command <c>install-code</c> of the container: <c>dotnet JulOS.dll install-code --app ID --origin URL --hub URL [--hub-inner URL]</c>. It makes the one-time install code of an app that the start package links before its first start (<see cref="IssueStartCode"/>) and
/// prints ONLY the code on the standard output (exit 0); a refusal goes to the error output with a stable code (exit 1), a wrong call exits with 2. Settings come as for <c>import-accounts</c>.
/// </summary>
public static class StartCodeCommand
{
    public const string Name = "install-code";
    private const string Usage = "usage: dotnet JulOS.dll install-code --app ID --origin URL --hub URL [--hub-inner URL]";

    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error)
    {
        string? app = null, origin = null, hub = null, inner = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--app" && i + 1 < args.Length && app is null) app = args[++i];
            else if (args[i] == "--origin" && i + 1 < args.Length && origin is null) origin = args[++i];
            else if (args[i] == "--hub" && i + 1 < args.Length && hub is null) hub = args[++i];
            else if (args[i] == "--hub-inner" && i + 1 < args.Length && inner is null) inner = args[++i];
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return 2; }
        }
        if (string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(hub)) { await error.WriteLineAsync(Usage); return 2; }

        try
        {
            var connection = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var db = Database.Create(connection, env("BASE_DB_PASSWORD_FILE"));
            var audit = new Base.Accounts.AuditStore(db, TimeProvider.System);
            var result = await new IssueStartCode(db, audit, TimeProvider.System).RunAsync(app.Trim(), origin.Trim(), hub.Trim(), inner?.Trim(), CancellationToken.None);
            if (result.Error is { } e) { await error.WriteLineAsync($"install-code: nothing was made: {e.Code}"); return 1; }
            await output.WriteLineAsync(result.Value);
            return 0;
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("install-code: nothing was made: " + ex.GetType().Name);
            return 1;
        }
    }
}
