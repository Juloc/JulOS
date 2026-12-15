using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The owner's one tap on Connect (decision 118, docs/STORE-LINK.md): an app that runs but has no link is linked IN PLACE. JulOS makes the install code for the address the app is reached at (the address its stack says it has, its last install here, the desk's origin that fits it,
/// else Caddy's proposal; the owner may type one on the page of the app), with the rights the app declares (<see cref="StoreRules.RightsFor"/>), and sends the docker app <c>POST /installs</c> with <c>connect: true</c> and the link to the hub: the docker app writes the link into the
/// app, restarts it and makes the address when it has none (steps link, restart, address); data and version stay. The store keeps a row of kind <c>connect</c> with the rights. The same start as <see cref="InstallApp"/> (<see cref="StoreStarter"/>), the same permission, and like it
/// no dangerous step. Refused for JulOS, the docker app and Caddy, for an app that is not installed and for one that is linked already. History: <c>store.connect</c>. The owner of the centre alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ConnectApp(StoreStarter starter) : Service<InstallInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(InstallInput input) => StoreStarter.Check(input);

    protected override ValueTask<Result<Guid>> Run(Call<InstallInput> c) => starter.RunAsync(c, connectMode: true);
}
