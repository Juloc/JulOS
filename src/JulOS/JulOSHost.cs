using JulOS.Vault;
using JulOS.Backup;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Access;
using JulOS.Desktop;
using Base.Web.Desk;
using JulOS.Hosts;
using JulOS.Errors;
using JulOS.Hub;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Base.Web.Settings;
using JulOS.Import;
using JulOS.Links;
using JulOS.Notify;
using JulOS.Store;
using JulOS.Tools;
using Npgsql;

namespace JulOS;

/// <summary>
/// JulOS's own part of an app on the base: its definition (id, name, roles, migrations) and the four calls. Everything else (the data sources, the accounts, the door,
/// the guard, the headers, the texts and files) is the base's. The tables of JulOS come with step 3 of docs/ON-BASE.md in the repository root.
/// </summary>
public static class JulOSHost
{
    public const string AppIdValue = "julos";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(JulOSHost).Assembly, "julos");

    /// <summary>Every migration set of the database in the order the host applies them (the accounts of the base, the settings of the base, JulOS): what a restore of the backup migrates with, also into the throw-away schema of the restore test.</summary>
    public static IReadOnlyList<MigrationSet> AllMigrations => [AccountsModule.Migrations, BaseApp.Migrations, Migrations];

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options { get { var desk = new DeskMemory(); return OptionsFor(new OwnerMemory(), new LinkHooks(desk), desk); } }

    /// <summary>The definition with the memory the menu's check of the owner reads (<see cref="OwnerMemory"/>) and the one the desktop reads (<see cref="DeskMemory"/>); <see cref="Build"/> registers the same instance for the services.</summary>
    private static BaseAppOptions OptionsFor(OwnerMemory owner, LinkHooks links, DeskMemory desk) => new(AppIdValue, "JulOS", typeof(JulOSHost).Assembly)
    {
        KeyboardResizes = true,          // the phone's keyboard makes the page smaller instead of lying over it: a program in the phone's frame keeps its keys and its picture (base decision 960)
        PartAssemblies = [SignInParts.Assembly],          // the sign-in code of JulOS.Core: its services, pages and texts (decision 791)
        Migrations = [Migrations],
        // the sign-in centre (docs/ON-BASE.md steps 3b and 3c): its address and its owner, instance settings (OPS-03)
        Settings = [JulOS.Setup.SetupRules.AddressRule, JulOS.Setup.SetupRules.DomainRule, IssuerSettings.Rule, IssuerOwner.Rule, ToolSettings.Rule, ToolCards.Rule, StoreSettings.DockerRule, StoreSettings.InnerRule, .. BackupSettings.Rules],
        // the door of the AI app's tool calls (decisions 22 to 27): the AI app connects to JulOS with the scope tools (the base's connect, CONTRACT-03) and its key opens the own door /api/tools/v1 (SEC-07)
        // how people come into an app (decisions 28 and 29, AUTH-11 of the base): a person who comes in by themselves is a member of JulOS with a role in ONE app; the hook writes it in the transaction. The roles of the apps are the centre's, the owner's alone
        // several accounts on one browser, switched in one press (base decision 1156); what the account that leaves had given to the apps ends then (EndAppSessionsOfAccount)
        SeveralAccounts = true,
        Registration = new RegistrationOptions { Role = "member" },
        // the apps that connect to JulOS (decisions 32 to 36): tools, signin, notify and ai; the hooks make the sign-in client and the entry at the AI app inside the base's grant, and take them away again when a right ends; an install code of the owner (or of the store) links an app at its first start
        Connect = links.Options(),
        // the desktop at / (step 5, decision 62): the origins a window may show and the apps of the search come from memory, never from a request
        Desk = new DeskOptions { AppOrigins = desk.Origins, Apps = desk.AppsFor, AppIcons = desk.IconFor, FramesOwnSignIn = true, OwnPlaces = true },
        Doors = [new ApiDoor(JulOS.Tools.ToolPaths.Prefix, ToolDoors.Check, ToolRules.BodyCap), new ApiDoor(JulOS.Vault.VaultPaths.Prefix, JulOS.Vault.VaultDoors.Check, JulOS.Vault.VaultRules.BodyCap),
            // the agents (the same paths as before: installed agents have them built in, decision 47) and the machines for connected apps with the right hosts (decision 56)
            new ApiDoor(HostPaths.AgentPrefix, HostDoors.CheckAgent, 4096), new ApiDoor(HostPaths.AppPrefix, HostDoors.CheckApp, 4096),
            new ApiDoor(HostPaths.ForwardPrefix, HostDoors.CheckForward, AgentForwardRules.BodyCap),
            // the waiting updates for connected apps with the right updates (docs/UPDATES-DOOR.md): the list, the start and the steps of a job
            new ApiDoor(JulOS.Updates.UpdatePaths.Prefix, JulOS.Updates.UpdateDoors.Check, JulOS.Updates.UpdatePaths.BodyCap),
            // the messages of connected apps (CONTRACT-04, decision 65): the key of an app with the right notify
            new ApiDoor(NotifyPaths.Path, NotifyDoors.Check, NotifyPaths.BodyCap),
            // the error reports of connected apps (decision 133): the key of an app with the right report, at most 64 KB
            new ApiDoor(JulOS.Errors.ErrorPaths.Path, JulOS.Errors.ErrorDoors.Check, JulOS.Errors.ErrorPaths.BodyCap) { Refuse = JulOS.Errors.ErrorDoors.Refuse },
            // the one Google client of JulOS for the linked apps that hold the strong right google (decision 144): GET only, the key of a live link
            new ApiDoor(JulOS.Google.GooglePaths.Path, JulOS.Google.GoogleDoors.Check, JulOS.Google.GooglePaths.BodyCap) { Refuse = JulOS.Google.GoogleDoors.Refuse },
            // the start of a connect with that client, registered so that JulOS passes Google's answer on to the app (decision 145): the same key and right
            new ApiDoor(JulOS.Google.GooglePaths.ReturnPath, JulOS.Google.GoogleDoors.Check, JulOS.Google.GooglePaths.ReturnBodyCap) { Refuse = JulOS.Google.GoogleDoors.Refuse },
            // the AI app hands over its key for apps.manage (decision 113): the key of the app that holds aihost, at the address that is tools.ai_origin
            new ApiDoor(AiPaths.Prefix, AiDoors.Check, AiPaths.BodyCap) { Refuse = AiDoors.Refuse },
            // the docker app's MCP tools: an install code for an app and whether an origin is linked (decision 119): the key of the live link that holds install, at the address that is store.dockerapp_origin
            new ApiDoor(JulOS.Store.StorePaths.Prefix, JulOS.Store.StoreDoors.Check, JulOS.Store.StorePaths.BodyCap) { Refuse = JulOS.Store.StoreDoors.Refuse }],
        // the sign-in centre's endpoints that are no pages, in the base's ONE list (SEC-03, decision 400 of the base): a test compares it with what the host maps. The tool doors lie under an own door (Doors above, SEC-07), which is its own declaration
        RawDoors = [.. IssuerPaths.RawDoors, .. HostPaths.FileDoors, .. JulOS.Google.GooglePaths.CallbackDoors],
        // the window an app in a cross-site frame of the desk opens to sign in runs authorize, the sign-in page and the page that moves on: none of them may cut its opener (decision 759 of the base)
        OpenerPaths = [IssuerPaths.Authorize],
        // the person's own tab of the AI area (decision 111): the switch for suggestion cards
        AiTab = new AiAppTab(CardChoicePage.Address, "aicards.tab", Ic.Bot),
        // the guided setup after the first account (decision 135): the steps are the base's, their pages are in Pages/Start
        Setup = JulOS.Setup.SetupSteps.All,
        Description = new Localized("The home of all apps: desktop, machines, remote access, sign-in.", "Das Zuhause aller Apps: Desktop, Rechner, Fernzugriff, Anmeldung."),
        Icon = "bookmark",
        AppIcon = "julos",          // the designed JulOS picture at the door, in the menu, the browser tab and the installed app
        // the menu: the start page, and the settings at the foot (and in the person menu). The first four are the phone's pill (the owner's priorities, night 12 Dec): Start, AI approvals, Machines, Store; the rest sits under "More"
        Places =
        [
            new("/", "nav.start", "home", Permissions.Session),
            new("/approvals", "nav.approvals", "bot", Permissions.Session),                  // step 4: what the AI asks to do, for everybody who is signed in
            new("/hosts", "nav.hosts", "monitor", Permissions.Session, Check: caller => desk.MachinesAppFor(caller.UserId) is null),          // the machines ("Rechner"): the hosts pages are for everybody who is signed in (user test 2026-12-12, #3); whoever has the connected machines app sees that tile instead, the pages stay
            // step 4, S4: the store for the owner of the centre (the pages check the owner again: a 403 for anybody else). It has its own side list (decision 150): Store and Installed (its administration is the menu's "Administration")
            new("/store", "nav.store", "grid", HubPermissions.Centre, Check: owner.IsOwner) { SideList = true, AdminHref = "/store/admin" },          // the menu's one "Administration" leads to the store's part while the person is in the store
            new("/store", "store.nav.store", "grid", HubPermissions.Centre, Check: owner.IsOwner, SubKey: "store.nav.store_sub") { Under = "/store" },
            new("/store/installed", "store.nav.installed", Ic.Refresh, HubPermissions.Centre, Check: owner.IsOwner, SubKey: "store.nav.installed_sub") { Under = "/store" },
            new("/centre", "nav.centre", "shield", HubPermissions.Centre, Check: owner.IsOwner),          // step 3c: for the owner of the centre; the menu shows it to him alone, another administrator who opens it gets a 403 (decision 18)
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            // the backup is a settings area of the owner (UI-12, night 12 Dec): the base adds Appearance, Account, AI and the installation around it
            new(BackupPage.Address, "settings.backup", "shield", HubPermissions.Centre, Check: owner.IsOwner, SettingsGroup: "settings.group.system", SubKey: "settings.sub.backup"),
            // the one Google client the linked apps may fetch (decision 144): the owner of the centre alone
            new(JulOS.Google.GooglePage.Address, "settings.google", "key", HubPermissions.Centre, Check: owner.IsOwner, SettingsGroup: "settings.group.system", SubKey: "settings.sub.google"),
            // whoever has the connected machines app has no tile of the hosts pages any more: adding, pairing and the agent's details are an area of their settings then
            new("/hosts", "nav.hosts", "monitor", Permissions.Session, Check: caller => desk.MachinesAppFor(caller.UserId) is not null, SettingsGroup: "settings.group.person", SubKey: "settings.sub.hosts") { AreaLast = true },
            // a person ends their own Google access in every app at once (decision 146): everybody who is signed in, for themselves
            new(JulOS.Google.GoogleEndPage.Address, "settings.google_end", "link", Permissions.Session, Check: _ => desk.GoogleInUse, SettingsGroup: "settings.group.person", SubKey: "settings.sub.google_end") { AreaLast = true },
            // the diagnose page: the state of the whole install, for the owner of the centre alone
            new(JulOS.Diagnose.DiagnosePage.Address, "settings.diagnose", "activity", HubPermissions.Centre, Check: owner.IsOwner, SettingsGroup: "settings.group.system", SubKey: "settings.sub.diagnose"),
        ],
        // the roles stay as the start app had them; they get their permissions with the features (steps 3 and later)
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied")),
            new("viewer", new Localized("Viewer", "Leser")),
        ],
    };

    /// <summary>Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host; <paramref name="options"/> lets it change the app's definition.</summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var owner = new OwnerMemory();
        var desk = new DeskMemory();
        var links = new LinkHooks(desk);
        builder.Services.AddSingleton(owner);
        builder.Services.AddSingleton(links);
        builder.Services.AddSingleton(desk);
        builder.Services.AddHttpContextAccessor();
        builder.AddBase(options is null ? OptionsFor(owner, links, desk) : options(OptionsFor(owner, links, desk)));
        AddTools(builder.Services);
        builder.Services.AddSingleton<IAiAzp, ToolAiAzp>();          // the one answer of JulOS to the sign-in code's seam (the discovery names the AI app's azp)
        builder.Services.AddScoped<JulOS.People.RequestAnswering>();
        builder.Services.AddScoped<Base.Ui.IHintNames, JulOS.People.AnswerNames>();          // the names in the hint after an answer to a request
        builder.Services.AddSignIn();          // the sign-in code of JulOS.Core: its services, stores, hook and logout delivery (docs/SIGNIN-SERVICE.md)
        AddAccess(builder.Services);
        AddLinks(builder.Services);
        AddStore(builder.Services);
        builder.Services.TryAddSingleton<JulOS.Setup.SetupHttp>();          // a test registers its own first, to reach a stand-in for Caddy's setup door (decision 128)
        builder.Services.AddSingleton<JulOS.Setup.CaddySetup>();
        builder.Services.AddSingleton<JulOS.Setup.SetupTicker>();          // the live status of the domain asks for its own refresh (decision 135)
        AddHosts(builder.Services);
        builder.Services.AddSingleton<JulOS.Updates.UpdateSender>();
        builder.Services.AddSingleton<JulOS.Updates.UpdateWorker>();          // a singleton of its own, so a test can run its rounds by hand
        builder.Services.AddHostedService(sp => sp.GetRequiredService<JulOS.Updates.UpdateWorker>());          // the list of waiting updates, their jobs and notices (docs/UPDATES-DOOR.md)
        AddBackup(builder.Services);
        builder.Services.AddSingleton<JulOS.Ai.AiChoiceCaller>();                // the AI switches of a person in their linked apps (base decision 1064)
        builder.Services.AddSingleton<JulOS.Ai.AiSwitches>();
        builder.Services.AddSingleton<JulOS.Google.GoogleGrantCaller>();          // ending a person's Google access asks the linked apps (decision 146)
        builder.Services.AddSingleton<JulOS.Google.GoogleGrant>();
        builder.Services.AddHostedService<JulOS.Google.GoogleRevokeWorker>();          // what an app did not take is tried again for a day
        builder.Services.AddSingleton<NotifyDedupe>();
        builder.Services.AddSingleton<NoticeDelivery>();
        builder.Services.AddSingleton<ForeignNotifyCheck>();          // the notify token of a foreign app (decision 129)
        builder.Services.AddSingleton<ApprovalNotices>();
        builder.Services.AddHostedService<JulOS.Errors.ErrorSweepWorker>();          // the daily sweep of the error reports (decision 133)
        builder.Services.AddSingleton<AboutMemory>();
        builder.Services.TryAddSingleton<AboutHttp>();          // a test registers its own first, to reach a stand-in for an app
        builder.Services.AddSingleton<AboutClient>();
        builder.Services.AddHostedService<DeskMemoryWorker>();
        builder.Services.AddHostedService<AboutWorker>();
        // a deleted person's apps end the Google access first. The LAST hook of all, on purpose: the hooks are asked in the order they are registered, and one that refused after this one would leave a person who lost Google for nothing
        builder.Services.AddSingleton<Base.Accounts.IPersonDeleting, JulOS.Google.GooglePersonDeleting>();
        var app = builder.Build();
        links.Bind(app.Services);
        desk.Bind(app.Services.GetRequiredService<TextCatalog>(), app.Services.GetRequiredService<IHttpContextAccessor>());
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });          // the agents' link (decision 47)
        app.UseBase();
        app.UsePeopleOwnerRule();          // only the pinned owner gives the role admin or touches the owner and the administrators at /people (decisions 18, 122, 131)
        app.Use(JulOS.People.PeopleRedirects.Run);          // the old addresses of the people lead to /persons
        app.MapBase();
        app.MapIssuerDoors();          // the sign-in centre's doors outside /api (IssuerPaths.RawDoors)
        app.MapVaultDoors();           // the vault under /api/vault/v1 (VaultPaths.RawDoors)
        app.MapHostDoors();            // the agent's enrolment, link and files, and the machines for apps (HostPaths)
        JulOS.Updates.UpdateDoors.MapUpdateDoors(app);          // the waiting updates under /api/updates/v1 (UpdatePaths.Doors)
        app.MapNotifyDoors();          // the messages of apps under /api/apps/notify (NotifyPaths.RawDoors)
        app.MapForeignNotifyDoors();   // the messages of a foreign app under /api/apps/notify/v1/foreign (NotifyPaths.RawDoors)
        app.MapErrorDoors();           // the error reports of apps under /api/apps/errors (ErrorPaths.RawDoors)
        JulOS.Google.GoogleDoors.MapGoogleDoors(app);          // the Google client for linked apps and the start of a connect, under /api/apps/v1 (GooglePaths)
        JulOS.Google.GoogleCallbackDoor.MapGoogleCallback(app);          // Google's one return address, passed on to the app that registered the start (GooglePaths.CallbackDoors)
        app.MapAiDoors();              // the AI app's handover of its key under /api/ai/v1 (AiPaths.RawDoors)
        app.MapStoreDoors();           // the docker app's door for install codes and link state under /api/store/v1 (StorePaths.RawDoors)
        app.MapLiveStream(JulOS.Store.InstallJob.Stream, JulOS.Hub.HubPermissions.Centre, _ => JulOS.Store.InstallJob.Topic);          // the progress of an install (the owner of the centre; the poll of the store tells it)
        app.MapLiveStream(JulOS.Setup.SetupTicker.Stream, JulOS.Hub.HubPermissions.Centre, _ => JulOS.Setup.SetupTicker.Topic);          // the status of the domain in the guided setup (the owner of the centre; the ticker names the region)
        app.MapToolDoors();            // the AI app's statements and approvals under /api/tools/v1 (ToolPaths.RawDoors)
        return app;
    }

    /// <summary>The way people come into an app (decisions 28 and 29): the rules, the invitation and the hook are the sign-in code's (<see cref="SignInParts.AddSignIn"/>); JulOS adds the worker that tells the owner of a request.</summary>
    private static void AddAccess(IServiceCollection services)
    {
        services.AddHostedService<RequestNoticeWorker>();          // the owner is told of a request to join an app
    }

    /// <summary>The app links (decisions 32 to 36): the entries at the AI app (a test registers its own stand-in first) and the worker that removes what could not be removed at once.</summary>
    private static void AddLinks(IServiceCollection services)
    {
        services.TryAddSingleton<IAiEntries, AiEntriesHttp>();
        services.TryAddSingleton<AiEntryMarks>();
        services.AddHostedService<AiPendingWorker>();
    }

    /// <summary>The store (decisions 37 to 40): its settings, the client of the docker app (a test registers its own HTTP first) and the worker that follows the jobs that run.</summary>
    private static void AddStore(IServiceCollection services)
    {
        services.AddSingleton<StoreSettings>();
        services.TryAddSingleton<StoreHttp>();
        services.AddSingleton<DockerAppClient>();
        services.AddSingleton<StoreMediaCache>();
        services.AddSingleton<Base.Accounts.IDeclaredScopes, DeclaredScopesFromCatalog>();          // the base's WidenConnect adds only what the catalog declares (decision 776)
        services.AddSingleton<StoreStarter>();
        services.AddSingleton<StoreMemory>();          // the count of updates and the queue of "Update all" (decision 150)
        services.AddSingleton<Base.Ui.IMenuBadges>(s => s.GetRequiredService<StoreMemory>());
        services.AddHostedService<InstallPollWorker>();
        services.AddHostedService<ForeignRolesWorker>();          // the roles a foreign app declares at its /api, every 10 minutes (decision 129)
    }

    /// <summary>The machines (decisions 46 to 56): the open links of the agents, the files they download, the updater and the limits of the agent's doors; the worker forgets old counters.</summary>
    private static void AddHosts(IServiceCollection services)
    {
        services.AddSingleton<AgentLinks>();
        services.AddSingleton<Base.Web.Desk.ISearchSource, HostSearch>();          // the person's machines in the search of the start menu
        services.AddSingleton<ForwardGates>();
        services.TryAddSingleton<AgentRelease>(_ => new AgentRelease());          // a test registers its own first, with a folder of made-up files
        services.AddSingleton<AgentUpdater>();
    }

    /// <summary>
    /// The backup (step 9a, decisions 70 and later): where it lives (the folder of the image and the data folder of the base), the secret key as the base resolved it, the connection again for the restore test, the runner and the worker.
    /// A test registers its own paths first (<c>TryAddSingleton</c>): the folder is a fixed path of the image and no new setting from outside exists (OPS-03).
    /// </summary>
    private static void AddBackup(IServiceCollection services)
    {
        services.TryAddSingleton(sp => BackupPaths.For(sp.GetRequiredService<IConfiguration>()["BASE_DATA"] ?? "data"));
        services.TryAddSingleton(sp => { var cfg = sp.GetRequiredService<IConfiguration>(); return new BackupKey(SecretBox.ResolveKey(cfg["BASE_SECRET_KEY"], cfg["BASE_DATA"] ?? "data")); });
        services.TryAddSingleton(sp => { var cfg = sp.GetRequiredService<IConfiguration>(); return new BackupDatabase(cfg["BASE_DB"] is { Length: > 0 } given ? given : BaseApp.DefaultConnection, cfg["BASE_DB_PASSWORD_FILE"]); });
        services.AddSingleton<BackupSettings>();
        services.AddSingleton<BackupStatusStore>();
        services.AddSingleton<RecoveryStore>();
        services.AddSingleton<BackupRunner>();
        services.AddHostedService<BackupWorker>();
    }

    /// <summary>The door for the AI app's tool calls (decisions 22 to 27): its setting, the sealing of the values of a request and the worker of the minute.</summary>
    private static void AddTools(IServiceCollection services)
    {
        services.AddSingleton<ToolSettings>();
        services.AddSingleton<ToolProposals>();
        services.AddHostedService<ToolSweepWorker>();
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await SignInParts.StartAsync(app.Services);
        await app.Services.GetRequiredService<DeskMemory>().LoadAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), CancellationToken.None);
        await app.Services.GetRequiredService<OwnerMemory>().LoadAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), CancellationToken.None);
        await app.StartAsync();
    }
}

public static class JulOSProgram
{
    public static async Task<int> Main(string[] args)
    {
        // a command of the container (docs/DEVELOPMENT.md): it does its work and ends; no server starts
        if (args is [ImportCommand.Name, .. var rest]) return await ImportCommand.RunAsync(rest, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [ImportConnectionsCommand.Name, .. var connectionArgs]) return await ImportConnectionsCommand.RunAsync(connectionArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [StartCodeCommand.Name, .. var codeArgs]) return await StartCodeCommand.RunAsync(codeArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [JulOS.Setup.SetupKeyCommand.Name, .. var setupArgs]) return await JulOS.Setup.SetupKeyCommand.RunAsync(setupArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [JulOS.Setup.SetupDomainCommand.Name, .. var domainArgs]) return await JulOS.Setup.SetupDomainCommand.RunAsync(domainArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [JulOS.SignInCopy.SignInCopyCommand.Name, .. var copyArgs]) return await JulOS.SignInCopy.SignInCopyCommand.RunAsync(copyArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        if (args is [BackupCommand.Name, .. var backupArgs]) return await BackupCommand.RunAsync(backupArgs, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
        var app = JulOSHost.Build(args);
        await JulOSHost.StartAsync(app);
        await app.WaitForShutdownAsync();
        return 0;
    }
}
