using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Backup;
using JulOS.Hub;
using JulOS.Store;

namespace JulOS.Setup;

/// <summary>Which of the steps of the guided setup are done now, asked live; <see cref="BeforeGuided"/>: the install had people before the guided setup came (decision 136), so no step applies to it.</summary>
public sealed record SetupProgress(bool Address, bool Apps, bool Backup, bool Family, bool BeforeGuided = false);

/// <summary>
/// What the live checks of the guided setup ask (decision 135): the address is done when the owner chose in the guide (<see cref="SetupRules.AddressKey"/>) or when the centre already has a real domain; apps when an install of the store started or finished; the backup when the
/// recovery key is confirmed; the family when there is a second person (active or invited). One batch, the owner of the centre alone (the checks run as the owner, so any other person's setup is "does not apply", never a refusal at a page).
/// </summary>
[NoTool("the guided setup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadSetupProgress : Service<None, SetupProgress>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<SetupProgress>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var settings = batch.Add("select key, value #>> '{}' from instance_settings where key in ('setup.address', 'oidc.issuer', 'setup.before_guided')", r => (Key: r.GetString(0), Value: r.TextOrNull(1)));
        var installs = batch.Add("select exists (select 1 from store_installs where kind = 'install' and state in ('running', 'done'))", r => r.GetBoolean(0));
        var recovery = batch.Add(RecoveryStore.StateSql, RecoveryStore.ReadState);
        var people = batch.Add("select count(*)::int from users", r => r.GetInt32(0));
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        string? Get(string key) => settings.Items.Where(s => s.Key == key).Select(s => s.Value).FirstOrDefault();
        var chosen = Get(SetupRules.AddressKey) is SetupRules.Home or SetupRules.Domain;
        var domain = SetupRules.IsRealDomain(IssuerRules.CheckIssuer(Get(IssuerSettings.Key)).Issuer);
        return new SetupProgress(chosen || domain, installs.Items.Single(), RecoveryStore.Parse(recovery.Items).State == "confirmed", people.Items.Single() > 1, Get(SetupRules.BeforeGuidedKey) == "true");
    }
}

/// <summary>What the page of the step "address" shows: the owner's choice so far (null, <c>home</c> or <c>domain</c>) and whether the start package left a certificate of JulOS's own authority to load.</summary>
public sealed record SetupAddressView(string? Chosen, bool Certificate, string? Domain = null);

/// <summary>The owner's choice of address and whether there is a certificate to offer; one trip, the owner alone.</summary>
[NoTool("the guided setup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadSetupAddress(JulOS.Backup.BackupPaths paths) : Service<None, SetupAddressView>
{
    public const string CertificateFile = "home-ca.crt";

    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<SetupAddressView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var chosen = batch.Add("select value #>> '{}' from instance_settings where key = 'setup.address'", r => r.GetString(0));
        var domain = batch.Add("select value #>> '{}' from instance_settings where key = 'setup.domain'", r => r.GetString(0));
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        return new SetupAddressView(chosen.Items.FirstOrDefault() is SetupRules.Home or SetupRules.Domain ? chosen.Items[0] : null, File.Exists(Path.Combine(paths.DataDir, CertificateFile)), domain.Items.FirstOrDefault());
    }
}

/// <summary>The certificate of JulOS's own authority as the start package left it (<see cref="ReadSetupAddress.CertificateFile"/> in the data folder): the bytes of the file, or <c>NotFound</c> when there is none.</summary>
[NoTool("the guided setup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadHomeCertificate(JulOS.Backup.BackupPaths paths) : Service<None, byte[]>
{
    public const int MaxBytes = 16 * 1024;

    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<byte[]>> Run(Call<None> c)
    {
        var owner = await c.Sql.QueryAsync(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.Ct, c.UserId);
        if (!owner.Single()) return CentreErrors.OwnerOnly;
        var path = Path.Combine(paths.DataDir, ReadSetupAddress.CertificateFile);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is 0 or > MaxBytes) return Error.NotFound();
        var bytes = await File.ReadAllBytesAsync(path, c.Ct);
        // only a certificate in PEM is handed out: a file that is anything else (a private key put there by mistake) is not a download
        return System.Text.Encoding.ASCII.GetString(bytes).Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal) && !System.Text.Encoding.ASCII.GetString(bytes).Contains("PRIVATE KEY", StringComparison.Ordinal) ? bytes : Error.NotFound();
    }
}

/// <summary>What the owner chose for the address: <c>How</c> is <see cref="SetupRules.Home"/> or <see cref="SetupRules.Domain"/>; <c>Domain</c> is the plain name that went to Caddy (only with the domain).</summary>
public sealed record SetupAddressInput(string How, string? Domain = null);

/// <summary>
/// "Only at home" or "with a domain of my own" as the owner chose it, and the domain that went to Caddy. Going back to "home" is allowed here; the PAGE refuses it while the domain really works (it asks Caddy), because only it knows Caddy's state. The history says it.
/// </summary>
[NoTool("the guided setup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class SaveSetupAddress(AuditStore audit) : Service<SetupAddressInput, None>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(SetupAddressInput input) =>
        input.How is SetupRules.Home or SetupRules.Domain && (input.Domain is null || SetupRules.CleanDomain(input.Domain) == input.Domain) ? null : CentreErrors.Field("how", "start.addr.how");

    protected override async ValueTask<Result<None>> Run(Call<SetupAddressInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, SetupRules.AddressKey, c.In.How);
        if (c.In.How == SetupRules.Domain && c.In.Domain is { } domain)
            await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, SetupRules.DomainKey, domain);
        await audit.AddAsync(c.Tx, c.Caller.Name, "setup.address", c.Client.Address, c.In.How + (c.In.Domain is null ? "" : " " + c.In.Domain), c.Ct);
        return new None();
    }
}

/// <summary>The installs of the store by id, as the step "apps" shows their progress (the same rows the store's progress page reads, <see cref="InstallJob.Progress"/>): at most 20, the owner alone, one trip, no call to the docker app.</summary>
[NoTool("the guided setup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadSetupInstalls : Service<IReadOnlyList<Guid>, IReadOnlyList<InstallRow>>
{
    public const int Max = 20;

    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(IReadOnlyList<Guid> input) => input is { Count: <= Max } ? null : CentreErrors.Field("jobs", "start.apps.jobs");

    protected override async ValueTask<Result<IReadOnlyList<InstallRow>>> Run(Call<IReadOnlyList<Guid>> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var rows = batch.Add($"select {StoreStore.Columns} from store_installs where id = any($1) order by started_at", StoreStore.Read, c.In.ToArray());
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        return rows.Items;
    }
}
