using Base.Accounts;
using Base.Data;
using Base.Web;

namespace JulOS.Setup;

/// <summary>
/// The command <c>setup-domain</c> of the container, the first-start way to the setup door until the owner's page exists (decision 128), and what the nightly test of the start package calls:
/// <c>dotnet JulOS.dll setup-domain --domain D --mode names --name label=host:port[+protected] [--name ...]</c> hands Caddy the domain and the names with the key
/// <c>setup-key</c> stored (sealed, opened by the base, sent to Caddy only), and <c>dotnet JulOS.dll setup-domain --status</c> prints how far each name is, one line per name
/// (<c>name dns cert route</c>) and <c>error CODE</c> when the apply failed. Mode <c>names</c> only: a provider's token never stands on a command line (the wildcard comes with the page). Starting is refused once any account exists (the owner
/// uses his page then), reading is not. A refusal goes to the error output with a stable code (exit 1), a wrong call exits with 2. Settings come as for <c>setup-key</c>.
/// </summary>
public static class SetupDomainCommand
{
    public const string Name = "setup-domain";
    private const string Usage = "usage: dotnet JulOS.dll setup-domain --domain D --mode names --name label=host:port[+protected] [--name ...] | --status";

    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error, SetupHttp? http = null)
    {
        string? domain = null, mode = null;
        var names = new List<SetupName>();
        var status = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--domain" && i + 1 < args.Length && domain is null) domain = args[++i];
            else if (args[i] == "--mode" && i + 1 < args.Length && mode is null) mode = args[++i];
            else if (args[i] == "--status" && !status) status = true;
            else if (args[i] == "--name" && i + 1 < args.Length && ParseName(args[++i]) is { } name) names.Add(name);
            else { await error.WriteLineAsync($"unknown, repeated or wrong argument: {args[i]}\n{Usage}"); return 2; }
        }
        if (status ? domain is not null || mode is not null || names.Count > 0 : string.IsNullOrWhiteSpace(domain) || mode != SetupModes.Names || names.Count == 0) { await error.WriteLineAsync(Usage); return 2; }

        try
        {
            var connection = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var db = Database.Create(connection, env("BASE_DB_PASSWORD_FILE"));
            var box = new SecretBox(SecretBox.ResolveKey(env("BASE_SECRET_KEY"), env("BASE_DATA") ?? "data"));
            var connections = new AppConnections(new AppConnectionStore(db, box, TimeProvider.System));
            var origin = (await db.QueryAsync(SetupLink.OriginSql, r => r.GetString(0), CancellationToken.None, StoreSetupKey.Scope)).FirstOrDefault();
            var (caddy, refusal) = await SetupLink.OpenAsync(origin, connections, CancellationToken.None);
            if (caddy is null) { await error.WriteLineAsync($"setup-domain: nothing was done: {refusal!.Code}"); return 1; }
            var client = new CaddySetup(http ?? new SetupHttp(), null);
            try
            {
                if (status)
                {
                    var read = await client.ReadAsync(caddy, CancellationToken.None);
                    foreach (var s in read.Steps) await output.WriteLineAsync($"{s.Name} {s.Dns} {s.Cert} {s.Route}");
                    if (read.Error is { } code) await output.WriteLineAsync("error " + code);
                    return 0;
                }
                if ((await db.QueryAsync("select count(*)::int from users", r => r.GetInt32(0), CancellationToken.None))[0] > 0) { await error.WriteLineAsync("setup-domain: nothing was done: already_set_up"); return 1; }
                await client.StartAsync(caddy, new SetupRequest(domain!.Trim(), SetupModes.Names, null, names), CancellationToken.None);
                await output.WriteLineAsync("setup-domain: started");
                return 0;
            }
            catch (CaddySetupException e) { await error.WriteLineAsync($"setup-domain: nothing was done: {e.Code}"); return 1; }
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("setup-domain: nothing was done: " + ex.GetType().Name);
            return 1;
        }
    }

    /// <summary><c>label=host:port</c> or <c>label=host:port+protected</c>; null when it is neither.</summary>
    private static SetupName? ParseName(string text)
    {
        var protectedName = text.EndsWith("+protected", StringComparison.Ordinal);
        if (protectedName) text = text[..^"+protected".Length];
        var eq = text.IndexOf('=');
        return eq > 0 && eq < text.Length - 1 ? new SetupName(text[..eq], text[(eq + 1)..], protectedName) : null;
    }
}
