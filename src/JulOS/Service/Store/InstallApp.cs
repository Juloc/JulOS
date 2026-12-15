using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The owner's one tap on Install (docs/ON-BASE.md step 4, S4, decisions 37 to 40, 118): JulOS makes the install code of S3 for <c>https://&lt;host&gt;</c> (installed by the store: <c>by_store</c>), sends the docker app <c>POST /installs</c> with the address, how the app is reached and the
/// link to the hub, and keeps a row of the job (<see cref="StoreStore"/>); the docker app does the work and shows the progress. The tile posts no address: it is the proposal of the docker app and Caddy (the page of the app may post one the owner typed). The code carries the rights
/// <see cref="StoreRules.RightsFor"/> says, kept in the row and shown on the job page. Everything is ONE transaction (<see cref="StoreStarter"/>, shared with <see cref="ConnectApp"/>). NO dangerous step (decision 118, the owner: "ein Tippen"): nothing is lost by an install, so no
/// confirmation is asked; reinstall and uninstall, which can lose data, keep theirs. The history gets <c>store.install</c> with the app, the address, how it is reached and the rights: never the code. The owner of the centre alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class InstallApp(StoreStarter starter) : Service<InstallInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(InstallInput input) => StoreStarter.Check(input);

    protected override ValueTask<Result<Guid>> Run(Call<InstallInput> c) => starter.RunAsync(c, connectMode: false);
}
