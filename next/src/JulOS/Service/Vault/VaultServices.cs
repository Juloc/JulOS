using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Vault;

// The four operations of the vault (decisions 41 to 45), one class each. They are services of the area Door: they run only behind the check of the vault door (the key of a connected app with the right "vault").
// A refusal is an answer (DoorRefusal), as at the tool doors. The namespace of the entries is the app the key belongs to (VaultAsk.AppId), never something the request says.

public static class VaultRefusals
{
    public static readonly DoorRefusal NoPerson = new(404, "unknown_person", "No such person."), BadKey = new(400, "bad_key", "The key is 1 to 100 characters of a-z 0-9 . _ - and starts with a letter or a digit."),
        NotFound = new(404, "not_found", "No such entry."), VersionNeeded = new(428, "version_needed", "If-Match is required: the version you saw, or 0 to create."),
        BadVersion = new(400, "bad_version", "If-Match is not a version."), BadJson = new(400, "bad_json", "The body is not one JSON value."),
        TooLarge = new(413, "too_large", "The value is larger than 64 KiB."), Full = new(409, "full", "This app holds as many entries or bytes for this person as it may."),
        Conflict = new(409, "conflict", "The entry is not at the version you said."), Failed = new(500, "failed", "The entry could not be opened.");
}

[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReadVaultEntries : Service<VaultAsk, DoorAnswer<VaultList>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<VaultList>>> Run(Call<VaultAsk> c)
    {
        if (await PersonSubs.FindAsync(c.Sql, c.In.Sub, c.Ct) is not { } user) return DoorAnswer<VaultList>.No(VaultRefusals.NoPerson);
        return DoorAnswer<VaultList>.Yes(new VaultList(await VaultStore.ListAsync(c.Sql, c.In.AppId, user, c.Ct)));
    }
}

[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReadVaultEntry(SecretBox box) : Service<VaultAsk, DoorAnswer<VaultEntry>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<VaultEntry>>> Run(Call<VaultAsk> c)
    {
        if (!VaultRules.IsKey(c.In.Key)) return DoorAnswer<VaultEntry>.No(VaultRefusals.BadKey);
        if (await PersonSubs.FindAsync(c.Sql, c.In.Sub, c.Ct) is not { } user) return DoorAnswer<VaultEntry>.No(VaultRefusals.NoPerson);
        var (entry, broken) = await VaultStore.ReadAsync(c.Sql, box, c.In.AppId, user, c.In.Key!, c.Ct);
        return entry is not null ? DoorAnswer<VaultEntry>.Yes(entry) : DoorAnswer<VaultEntry>.No(broken ? VaultRefusals.Failed : VaultRefusals.NotFound);
    }
}

[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class PutVaultEntry(SecretBox box, TimeProvider clock) : Service<VaultAsk, DoorAnswer<VaultWritten>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<VaultWritten>>> Run(Call<VaultAsk> c)
    {
        static DoorAnswer<VaultWritten> No(DoorRefusal r) => DoorAnswer<VaultWritten>.No(r);
        var ask = c.In;
        if (!VaultRules.IsKey(ask.Key)) return No(VaultRefusals.BadKey);
        if (ask.IfMatch is null) return No(VaultRefusals.VersionNeeded);
        if (VaultRules.ParseVersion(ask.IfMatch) is not { } expected) return No(VaultRefusals.BadVersion);
        var body = ask.Body ?? [];
        if (body.Length > VaultRules.MaxValueBytes) return No(VaultRefusals.TooLarge);
        if (!VaultRules.TryJson(body, out var json)) return No(VaultRefusals.BadJson);
        if (await PersonSubs.FindAsync(c.Tx, ask.Sub, c.Ct) is not { } user) return No(VaultRefusals.NoPerson);
        var (outcome, version) = await VaultStore.PutAsync(c.Tx, box, ask.AppId, user, ask.Key!, expected, json, clock.GetUtcNow(), c.Ct);
        return outcome switch
        {
            VaultStore.Outcome.Done => DoorAnswer<VaultWritten>.Yes(new VaultWritten(ask.Key!, version)),
            VaultStore.Outcome.Full => No(VaultRefusals.Full),
            _ => DoorAnswer<VaultWritten>.Yes(new VaultWritten(ask.Key!, version, Conflict: true)),
        };
    }
}

[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class DeleteVaultEntry : Service<VaultAsk, DoorAnswer<VaultWritten>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<VaultWritten>>> Run(Call<VaultAsk> c)
    {
        static DoorAnswer<VaultWritten> No(DoorRefusal r) => DoorAnswer<VaultWritten>.No(r);
        var ask = c.In;
        if (!VaultRules.IsKey(ask.Key)) return No(VaultRefusals.BadKey);
        if (ask.IfMatch is null) return No(VaultRefusals.VersionNeeded);
        if (VaultRules.ParseVersion(ask.IfMatch) is not { } expected) return No(VaultRefusals.BadVersion);
        if (await PersonSubs.FindAsync(c.Tx, ask.Sub, c.Ct) is not { } user) return No(VaultRefusals.NoPerson);
        var (outcome, version) = await VaultStore.DeleteAsync(c.Tx, ask.AppId, user, ask.Key!, expected, c.Ct);
        return outcome switch
        {
            VaultStore.Outcome.Done => DoorAnswer<VaultWritten>.Yes(new VaultWritten(ask.Key!, 0)),
            VaultStore.Outcome.Missing => No(VaultRefusals.NotFound),
            _ => DoorAnswer<VaultWritten>.Yes(new VaultWritten(ask.Key!, version, Conflict: true)),
        };
    }
}
