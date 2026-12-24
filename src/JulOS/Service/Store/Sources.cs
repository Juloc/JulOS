using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Store;

// The sources of apps of the docker app, from the store (decision 156, docs/STORE-LINK.md): the docker app keeps them and judges the address; JulOS names the signed-in person (their sub) and keeps nothing but a history line. The owner of the centre alone, never a tool.

/// <summary>What the administration shows: the sources (null: there is no list, a docker app without the door, or a refusal) and, when the docker app refused, its code.</summary>
public sealed record StoreSourcesView(IReadOnlyList<StoreSource>? Sources, string? Problem);

public sealed record SourceKeyInput(Guid Id);

/// <summary><see cref="Confirm"/>: the person has read that apps of this source stay.</summary>
public sealed record SourceRemoveInput(Guid Id, bool Confirm);

/// <summary>The list of sources. Two calls to the database and one to the docker app.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStoreSources(DockerAppClient docker) : Service<None, StoreSourcesView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<StoreSourcesView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        var sub = batch.Add(PersonSubs.OfSql, r => r.GetGuid(0), c.UserId);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        try
        {
            var session = await docker.OpenAsync(StoreSettings.Parse(config.Items), c.Ct);
            // no sub: this person has never signed in to any app, so the docker app cannot know them
            if (sub.Items.Count == 0) return new StoreSourcesView(null, "unknown_person");
            return new StoreSourcesView(await session.SourcesAsync(sub.Items[0], c.Ct), null);
        }
        catch (DockerAppException e) { return new StoreSourcesView(null, e.Code == "no_sources_door" ? null : e.Code); }
    }
}

/// <summary>
/// Adds a source and lets the docker app read it at once. A step that brings programs from elsewhere (AUTH-15: the button of the dialog is the confirmation). The token of a private source goes through once: it is not stored, not logged and not in the history, which
/// gets <c>store.source.add</c> with the name and the address.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class AddStoreSource(AuditStore audit, DockerAppClient docker, NpgsqlDataSource db) : Service<SourceInput, StoreSource>
{
    public const string Purpose = "store.source";

    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, Secret = true };

    /// <summary>The input as it is sent: trimmed, an empty optional field is none.</summary>
    private static SourceInput Clean(SourceInput i)
    {
        static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return new(i.Name?.Trim() ?? "", i.Url?.Trim() ?? "", Optional(i.Branch), Optional(i.Folder), Optional(i.Token));
    }

    /// <summary>Only what JulOS judges itself: the lengths and that the address is an https one. Which address is allowed is the docker app's to say.</summary>
    protected override Error? Validate(SourceInput input)
    {
        var i = Clean(input);
        var v = new Validator();
        static bool Bad(string? text, int max) => text is not null && (text.Length > max || text.Any(char.IsControl));
        if (i.Name.Length == 0 || Bad(i.Name, StoreRules.MaxSourceName)) v.Fail("name", "store.source_name");
        if (Bad(i.Url, StoreRules.MaxSourceAddress) || !i.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || i.Url.Any(char.IsWhiteSpace) || !Uri.TryCreate(i.Url, UriKind.Absolute, out var u) || u.Host.Length == 0)
            v.Fail("url", "store.source_url");
        else if (u.UserInfo.Length > 0) v.Fail("url", "store.source_url_key");          // a name or key in the address would be written into the history
        if (Bad(i.Branch, StoreRules.MaxBranch)) v.Fail("branch", "store.source_branch");
        if (Bad(i.Folder, StoreRules.MaxFolder)) v.Fail("folder", "store.source_folder");
        if (Bad(i.Token, StoreRules.MaxToken) || i.Token?.Any(char.IsWhiteSpace) == true) v.Fail("token", "store.source_token");
        return v.Error;
    }

    protected override async ValueTask<Result<StoreSource>> Run(Call<SourceInput> c)
    {
        var input = Clean(c.In);
        try
        {
            var open = await SourceGate.OpenAsync(db, docker, c.UserId, c.Ct);
            if (!open.Ok) return open.Error!;
            var added = await open.Value.Session.AddSourceAsync(open.Value.Person, input, c.Ct);
            // scheme, host and path only: a query or a fragment may carry a key
            var address = new Uri(input.Url);
            await audit.AddAsync(c.Caller.Name, "store.source.add", c.Client.Address, $"{input.Name} ({address.Scheme}://{address.Authority}{address.AbsolutePath})", c.Ct);
            return added;
        }
        catch (DockerAppException e) { return SourceGate.From(e); }
    }
}

/// <summary>Reads a source anew; true when it could be read. History: <c>store.source.fetch</c>.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class FetchStoreSource(AuditStore audit, DockerAppClient docker, NpgsqlDataSource db) : Service<SourceKeyInput, bool>
{
    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<bool>> Run(Call<SourceKeyInput> c)
    {
        try
        {
            var open = await SourceGate.OpenAsync(db, docker, c.UserId, c.Ct);
            if (!open.Ok) return open.Error!;
            var read = await open.Value.Session.FetchSourceAsync(open.Value.Person, c.In.Id, c.Ct);
            await audit.AddAsync(c.Caller.Name, "store.source.fetch", c.Client.Address, "source " + c.In.Id.ToString("D"), c.Ct);
            return read;
        }
        catch (DockerAppException e) { return SourceGate.From(e); }
    }
}

/// <summary>Removes a source (AUTH-15: the button is the confirmation). Apps installed from it stay; the docker app asks for <see cref="SourceRemoveInput.Confirm"/> then. History: <c>store.source.remove</c>.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class RemoveStoreSource(AuditStore audit, DockerAppClient docker, NpgsqlDataSource db) : Service<SourceRemoveInput, None>
{
    public const string Purpose = "store.source_remove";

    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<SourceRemoveInput> c)
    {
        try
        {
            var open = await SourceGate.OpenAsync(db, docker, c.UserId, c.Ct);
            if (!open.Ok) return open.Error!;
            await open.Value.Session.RemoveSourceAsync(open.Value.Person, c.In.Id, c.In.Confirm, c.Ct);
            await audit.AddAsync(c.Caller.Name, "store.source.remove", c.Client.Address, "source " + c.In.Id.ToString("D"), c.Ct);
            return new None();
        }
        catch (DockerAppException e) { return SourceGate.From(e); }
    }
}

/// <summary>What the three changes share: who may, the connection to the docker app, the sub of the signed-in person (never one of the request) and the refusals in JulOS's words.</summary>
internal static class SourceGate
{
    public static readonly Error Gone = Error.NotFound("store.source_gone", "There is no such source (anymore).");

    public static async ValueTask<Result<(DockerSession Session, Guid Person)>> OpenAsync(NpgsqlDataSource db, DockerAppClient docker, Guid userId, CancellationToken ct)
    {
        StoreConfig config;
        List<Guid> sub;
        await using (var tx = await SqlTx.BeginAsync(db, ct))
        {
            if (!await AppRegistry.IsOwnerAsync(tx, userId, ct)) return CentreErrors.OwnerOnly;
            config = StoreSettings.Parse(await tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, ct));
            sub = await tx.QueryAsync(PersonSubs.OfSql, r => r.GetGuid(0), ct, userId);
            await tx.CommitAsync(ct);
        }
        if (sub.Count == 0) return StoreErrors.From(new DockerAppException("unknown_person"));
        return (await docker.OpenAsync(config, ct), sub[0]);
    }

    /// <summary>A refusal of the docker app: <c>invalid</c> names its fields, a source that is gone is said so, every other code has its own sentence.</summary>
    public static Error From(DockerAppException e)
    {
        if (e.Code == "not_found") return Gone;
        if (e.Code == "invalid")
        {
            var v = new Validator();
            foreach (var field in e.Fields)
                if (field is "name" or "url" or "branch" or "folder" or "token") v.Fail(field, "store.source_" + field);
            if (v.Error is { } wrong) return wrong;
        }
        return StoreErrors.From(e);
    }
}
