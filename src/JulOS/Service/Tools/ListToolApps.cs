using Base.Core;
using Base.Service;

namespace JulOS.Tools;

/// <summary>
/// The apps the AI app may name in a call (<c>GET /api/tools/v1/apps</c>, decision 113): every app that is linked with the right <c>tools</c> and an id of its own, as <see cref="ToolStore.TargetsSql"/> says (which leaves out the AI app itself), so the AI app lists its tool
/// targets without a hand step on the page of the tools. Each entry is the id the app has itself (the claim <c>app</c> of a statement), its name in the centre and its address. At most <see cref="Max"/>, by name. Only the key of the AI app comes in (<see cref="ToolDoors.Check"/>);
/// nothing person-bound is read, so the list is the same for every client.
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class ListToolApps : Service<None, ToolApps>
{
    public const int Max = 200;

    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<ToolApps>> Run(Call<None> c) =>
        new ToolApps(await c.Sql.QueryAsync($"select g.tool_app, g.name, g.origin from ({ToolStore.TargetsSql}) g order by lower(g.name), g.origin limit {Max}", r => new ToolAppEntry(r.GetString(0), r.GetString(1), r.GetString(2)), c.Ct));
}
