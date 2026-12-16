using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using JulOS.Hub;

namespace JulOS.SignIn;

/// <summary>
/// JulOS.SignIn: the program that serves signing in alone (docs/SIGNIN-SERVICE.md, step 1). It is built from the same code as JulOS (<c>JulOS.Core</c>: the issuer, the people's ways into an app, the pages of a refused sign-in; the base: the sign-in, the passkeys, the account,
/// the registration and the invitation) and has an app id of its own (so its cookies differ from JulOS's), the same issuer address setting and the same tables, in a database of its own. It serves no desktop, store, tools, machines, vault, backup or notices, and it starts no worker but the delivery of logouts.
/// Nothing runs it yet: JulOS still serves everything.
/// </summary>
public static class SignInHost
{
    /// <summary>
    /// The id of this program, NOT JulOS's (<c>julos</c>): the base names every cookie from the app id (<c>Cookies.Name</c>: the session <c>sid</c>, the sign-in step, the remembered device, the hint, the language), and the base has no
    /// prefix option of its own, so the id is the one handle. Two programs on the one origin <c>os.&lt;domain&gt;</c> must not read or overwrite each other's cookies (docs/SIGNIN-SERVICE.md, decision 131).
    /// The passkeys do not follow the id: their relying party is the setting <c>site.address</c> (<c>PasskeySite</c>), which the copy brings over, so it stays <c>os.&lt;domain&gt;</c> and every passkey keeps working.
    /// The hyphen keeps it apart from every name JulOS makes (<c>julos_sid</c> against <c>julos-signin_sid</c>).
    /// </summary>
    public const string AppIdValue = "julos-signin";

    /// <summary>The scripts of the tables this program owns: the same files as in JulOS (set "signin" here, set "julos" there).</summary>
    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(SignInHost).Assembly, "signin");

    public static BaseAppOptions Options => new(AppIdValue, "JulOS", typeof(SignInHost).Assembly)
    {
        PartAssemblies = [SignInParts.Assembly],          // the sign-in code of JulOS.Core: its services, pages and texts (decision 791)
        Migrations = [Migrations],
        // the address of the centre and its owner: the same instance settings as in JulOS (OPS-03)
        Settings = [IssuerSettings.Rule, IssuerOwner.Rule],
        // how people come into an app (decisions 28 and 29): the same role and the hook of the sign-in code
        Registration = new RegistrationOptions { Role = "member" },
        // the doors outside /api, the ONE list of the sign-in code (SEC-03); the window of a framed app's sign-in keeps its opener (decision 115)
        RawDoors = [.. IssuerPaths.RawDoors],
        OpenerPaths = [IssuerPaths.Authorize],
        // the account, the people and the invitation of the base; no settings, no AI pages (they are JulOS's)
        BaseApp = BasePageSet.Account | BasePageSet.People,
        Description = new Localized("Signing in for all apps.", "Die Anmeldung für alle Apps."),
        Icon = "bookmark",
        Places = [],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied")),
            new("viewer", new Localized("Viewer", "Leser")),
        ],
    };

    /// <summary>Makes the program. The connection string comes from the setting BASE_DB, a database of its own. <paramref name="configure"/> lets a test change the host; <paramref name="options"/> lets it change the definition.</summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        builder.AddBase(options is null ? Options : options(Options));
        builder.Services.AddSignIn();
        var app = builder.Build();
        app.UseBase();
        app.UsePeopleOwnerRule();      // only the pinned owner gives the role admin or touches an administrator at /people (decisions 18, 122, 131)
        app.MapBase();
        app.MapIssuerDoors();          // the doors outside /api: discovery, JWKS, authorize, token, userinfo, end-session (IssuerPaths.RawDoors)
        return app;
    }

    /// <summary>Brings the schema up to date (and writes the setup code to the log while there is no account), then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await SignInParts.StartAsync(app.Services);
        await app.StartAsync();
    }
}

public static class SignInProgram
{
    public static async Task<int> Main(string[] args)
    {
        var app = SignInHost.Build(args);
        await SignInHost.StartAsync(app);
        await app.WaitForShutdownAsync();
        return 0;
    }
}
