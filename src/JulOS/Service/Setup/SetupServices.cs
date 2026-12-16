using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Setup;

/// <summary>One name of the setup as the owner gives it.</summary>
public sealed record SetupNameInput(string? Label, string? Upstream, bool Protected);

/// <summary>The domain the owner hands Caddy: mode <c>wildcard</c> needs the provider (<c>netcup</c>, its token members), mode <c>names</c> needs none.</summary>
public sealed record DomainSetupInput(string? Domain, string? Mode, string? ProviderKind, Dictionary<string, string>? Token, List<SetupNameInput>? Names);

/// <summary>What the owner is told when Caddy took the setup: the domain and how many names; the progress is read with <see cref="ReadDomainSetup"/>.</summary>
public sealed record SetupStarted(string Domain, int Names);

/// <summary>Where the setup door is and the key for it: the connection of the kind <c>app</c> with the scope <c>setup</c> (<see cref="StoreSetupKey"/>), opened by the base.</summary>
internal static class SetupLink
{
    public const string OriginSql = "select origin from app_connections where kind = 'app' and $1 = any(scopes) order by linked_at desc limit 1";

    public static Error From(CaddySetupException e)
    {
        var code = "setup." + (e.Code.StartsWith("setup_", StringComparison.Ordinal) ? e.Code["setup_".Length..] : e.Code);
        var text = "Caddy did not take the setup: " + e.Code;
        return e.Code switch
        {
            SetupCodes.NotStarted => Error.NotFound(code, text),
            "invalid_request" or "invalid_domain" or "invalid_mode" or "provider_required" or "invalid_provider" or "provider_unsupported" or "invalid_token" or "invalid_names" or "gate_not_configured" or "name_refused" => Error.Invalid(code, text),
            _ => Error.Conflict(code, text),
        };
    }

    /// <summary>The connection to Caddy's setup door, or the refusal that says why there is none (<c>setup.off</c>).</summary>
    public static async Task<(AppConnection? Connection, Error? Error)> OpenAsync(string? origin, AppConnections connections, CancellationToken ct)
    {
        if (origin is null || await connections.GetAsync(origin, ct) is not { } c || !c.Scopes.Contains(StoreSetupKey.Scope)) return (null, From(new CaddySetupException(SetupCodes.Off)));
        return (c, null);
    }
}

/// <summary>
/// The owner hands Caddy the domain and the first names ONCE (decision 128; Caddy's door <c>POST /api/apps/v1/setup/domain</c>): the key JulOS holds for the door (<see cref="StoreSetupKey"/>) is the Bearer, the answer is 202 and Caddy does the rest (provider, certificates, routes). The
/// call is the bounded, guarded one of <see cref="CaddySetup"/>; a refusal of Caddy comes back as one fixed code with a text in both languages (<c>err.setup.&lt;code&gt;</c>), never as the other server's text. The owner of the centre alone. No step-up yet: no page or door reaches this service, and the page that will (after the owner's mockup) adds "Really?" as <c>StepUp = "setup.domain"</c> (its text <c>stepup.for.setup.domain</c> is in the files already), because a domain is handed over once. The
/// history says that the setup began and for which domain, never the provider's token. There is no page yet (the owner's mockup is awaited).
/// </summary>
[NoTool("the setup of the domain is the owner's one-time step, not a tool (TOOL-04)")]
public sealed class StartDomainSetup(AppConnections connections, CaddySetup caddy, AuditStore audit) : Service<DomainSetupInput, SetupStarted>
{
    public const int MaxNames = 10;
    /// <summary>The critical step (AUTH-15): the domain goes to Caddy once and the token of the DNS provider goes with it; the button of the form is the confirmation.</summary>
    public const string Purpose = "setup.domain";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { Secret = true, StepUp = Purpose };

    protected override Error? Validate(DomainSetupInput input)
    {
        var v = new Validator();
        v.Text("domain", input.Domain, 253);
        v.OneOf("mode", input.Mode, [SetupModes.Wildcard, SetupModes.Names]);
        if (input.Names is not { Count: >= 1 and <= MaxNames }) v.Fail("names", Validator.NotValid);
        else
            foreach (var n in input.Names)
            {
                if (n is null) { v.Fail("names", Validator.NotValid); break; }
                v.Text("names", n.Label, 63);
                v.Text("names", n.Upstream, 300);
            }
        if (input.ProviderKind is not null) v.Text("provider", input.ProviderKind, 30);
        if (input.Token is { Count: > 6 }) v.Fail("provider", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<SetupStarted>> Run(Call<DomainSetupInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var origin = (await c.Tx.QueryAsync(SetupLink.OriginSql, r => r.GetString(0), c.Ct, StoreSetupKey.Scope)).FirstOrDefault();
        var (connection, refusal) = await SetupLink.OpenAsync(origin, connections, c.Ct);
        if (refusal is { } off) return off;
        var input = c.In;
        var provider = input.ProviderKind is { Length: > 0 } kind ? new SetupProvider(kind.Trim(), input.Token ?? []) : null;
        var request = new SetupRequest(input.Domain!.Trim(), input.Mode!, provider, [.. input.Names!.Select(n => new SetupName(n.Label!.Trim(), n.Upstream!.Trim(), n.Protected))]);
        try { await caddy.StartAsync(connection!, request, c.Ct); }
        catch (CaddySetupException e) { return SetupLink.From(e); }
        await audit.AddAsync(c.Tx, c.Caller.Name, "setup.domain.start", c.Client.Address, $"{request.Domain} mode={request.Mode} names={request.Names.Count}", c.Ct);
        return new SetupStarted(request.Domain, request.Names.Count);
    }
}

/// <summary>The two modes of the door.</summary>
public static class SetupModes
{
    public const string Wildcard = "wildcard", Names = "names";
}

/// <summary>How far each name is (<c>GET /api/apps/v1/setup/domain</c>): the owner alone; <c>setup.not_started</c> before the first call. No page yet.</summary>
[NoTool("the setup of the domain is the owner's one-time step, not a tool (TOOL-04)")]
public sealed class ReadDomainSetup(AppConnections connections, CaddySetup caddy) : Service<None, SetupStatus>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<SetupStatus>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var origin = batch.Add(SetupLink.OriginSql, r => r.GetString(0), StoreSetupKey.Scope);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        var (connection, refusal) = await SetupLink.OpenAsync(origin.Items.FirstOrDefault(), connections, c.Ct);
        if (refusal is { } off) return off;
        try { return await caddy.ReadAsync(connection!, c.Ct); }
        catch (CaddySetupException e) { return SetupLink.From(e); }
    }
}
