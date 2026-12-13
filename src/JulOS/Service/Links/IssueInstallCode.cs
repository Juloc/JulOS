using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Links;

/// <summary>
/// The owner makes an install code for an app that is not there yet (docs/ON-BASE.md step 4, decisions 32 to 36; the old <c>POST /api/apps/install-code</c> with the owner in place of the Docker app): one-time (<c>jos_inst_</c> and 256 bits), 30 minutes, bound to ONE origin, and a newer code
/// for the same origin takes the place of an older unused one. What the app may be given is in the code: the rights (cut to what JulOS offers), its name and id, the sign-in addresses and roles. The app presents the code at its first start (<c>install.json</c>, the base's
/// <see cref="ConnectOptions.Install"/> hook, <see cref="LinkHooks"/>) and links itself with no browser. A link that is live is not replaced by a code of the owner (a store that installed it may replace it); JulOS's own address and the AI app's are refused. A step with a step-up
/// whose proof is used up (AUTH-15), for the owner alone. The answer holds the code ONCE (<see cref="ServiceInfo.Secret"/>); the history has <c>link.install.issue</c> with the app and its rights, never the code.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class IssueInstallCode(AuditStore audit, TimeProvider clock, ToolSettings tools, IAiEntries ai) : Service<InstallCodeInput, InstallCodeMade>
{
    public const string Purpose = "link.install";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, SpendsProof = true, Secret = true };

    protected override Error? Validate(InstallCodeInput input)
    {
        var v = new Validator();
        LinkRules.CleanInstall(input, v);
        return v.Error;
    }

    protected override async ValueTask<Result<InstallCodeMade>> Run(Call<InstallCodeInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var request = LinkRules.CleanInstall(c.In, new Validator());
        var centre = await IssuerAddress.ReadAsync(c.Tx, c.Ct);
        var site = (await c.Tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), c.Ct)).FirstOrDefault();
        if (LinkRules.OwnOrigin(request.Origin, centre, await tools.AiOriginAsync(c.Ct), site)) return CentreErrors.Field("origin", "link.own");
        if (request.WantsSignIn && centre is null) return LinkErrors.CentreOff;
        if (request.Scopes.Contains(LinkRules.Ai) && await ai.BaseAsync(c.Ct) is null) return LinkErrors.AiOff;
        // an app that is linked already is not taken over by accident: the owner unlinks it first (a store may replace what it installed, with its own code)
        if ((await c.Tx.QueryAsync("select 1 from connected_apps where lower(origin) = lower($1) and key_hash is not null and revoked_at is null", r => r.GetInt32(0), c.Ct, request.Origin)).Count > 0) return LinkErrors.AlreadyLinked;
        var code = LinkRules.NewCode();
        if (!await InstallCodes.IssueAsync(c.Tx, LinkRules.Hash(code), request, null, c.UserId, clock.GetUtcNow(), c.Ct)) return LinkErrors.TooMany;
        await audit.AddAsync(c.Tx, c.Caller.Name, "link.install.issue", c.Client.Address, $"{request.Name ?? request.Origin} ({request.Origin}) scopes={string.Join(",", request.Scopes)}", c.Ct);
        return new InstallCodeMade(code, request.Origin, clock.GetUtcNow() + LinkRules.CodeLifetime);
    }
}

/// <summary>The refusals the links share. Each code has a text in both languages (I18N-02).</summary>
internal static class LinkErrors
{
    public static readonly Error AlreadyLinked = Error.Conflict("link.already_linked", "This app is linked already. Unlink it first.");
    public static readonly Error CentreOff = Error.Conflict("link.centre_off", "The sign-in centre has no address yet.");
    public static readonly Error AiOff = Error.Conflict("link.ai_off", "The AI app is not connected to JulOS.");
    public static readonly Error TooMany = Error.Conflict("link.too_many", "Too many install codes are open. Wait or let some run out.");
}
