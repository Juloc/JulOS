using Base.Core;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>The refusals the store shares. Each code has a text in both languages (I18N-02): <c>err.store.&lt;code&gt;</c>, a field's <c>form.error.store.&lt;code&gt;</c>.</summary>
internal static class StoreErrors
{
    public static readonly Error Busy = Error.Conflict("store.busy", "A job of this app is still running.");
    public static readonly Error NotThere = Error.NotFound("store.not_there", "This install is not there (anymore).");
    public static readonly Error NoPage = Error.Conflict("store.no_page", "The docker app cannot propose an address for this app.");
    public static readonly Error SystemApp = Error.Conflict("store.system_app", "A system app is only updated, never uninstalled or reinstalled here.");

    public static readonly Error RenewWaits = Error.Conflict("store.renew_waits", "The docker app has to be updated first, so that your settings are kept.");

    public static readonly Error NotConnectable = Error.Conflict("store.not_connectable", "JulOS, the docker app and Caddy are not linked in place.");
    public static readonly Error NotLinked = Error.Conflict("store.not_linked", "This app has no live link to JulOS.");
    public static readonly Error NoStackAddress = Error.Conflict("store.no_stack_address", "The docker app does not say where this app runs, so nothing is granted.");
    public static readonly Error NotDeclared = Error.Conflict("store.not_declared", "This app does not say that it needs this right.");
    /// <summary>The app's base is older than <see cref="JulOS.Links.LinkRules.MinBaseVersion"/> (decision 125). The version in the texts is that constant; a test keeps them in step.</summary>
    public static readonly Error BaseTooOld = Error.Conflict("store.base_too_old", $"This app is too old for JulOS. Update it first (it needs base {JulOS.Links.LinkRules.MinBaseVersion} or newer).");
    public static readonly Error AlreadyLinked = Error.Conflict("store.already_linked", "This app is linked already.");

    /// <summary>A refusal or a failure of the docker app as one of its fixed codes (<see cref="StoreRules.Code"/>): another text of the outside server never gets here.</summary>
    public static Error From(DockerAppException e) => e.Code == "not_found" ? Error.NotFound("store.not_found", "The docker app does not know this app.") : e.Code == "system_app" ? SystemApp : e.Code == "no_page" ? NoPage : Error.Conflict("store." + e.Code, "The docker app refused: " + e.Code);

    public static Error Field(string field, string code) => CentreErrors.Field(field, code);

    /// <summary>Whether the caller is the owner and what the settings say, in ONE trip (a batch of the request's connection).</summary>
    public static async ValueTask<(bool Owner, StoreConfig Config)> OwnerAndConfigAsync(Base.Data.SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var owner = batch.Add(IsOwnerSql, r => r.GetBoolean(0), userId);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        await batch.RunAsync(ct);
        return (owner.Items.Single(), StoreSettings.Parse(config.Items));
    }

    /// <summary>The one statement of a read that says whether the caller is the owner of the centre (the store is the owner's alone, as the whole administration: decision 18).</summary>
    public static readonly string IsOwnerSql = $"select coalesce(({IssuerOwner.IdSql}) = $1, false)";
}
