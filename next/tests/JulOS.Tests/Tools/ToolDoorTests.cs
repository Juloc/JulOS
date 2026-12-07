using Base.Web;
using ToolPaths = JulOS.Tools.ToolPaths;
using JulOS.Tests.Import;
using JulOS.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Tools;

/// <summary>The endpoints of the door for the AI app's tool calls are not pages, so the base cannot list them (SEC-03): the app lists them (<see cref="ToolPaths.RawDoors"/>) and this test keeps the list equal to what the host maps.</summary>
public class ToolDoorTests
{
    [Fact]
    public async Task The_list_of_the_doors_of_the_tools_is_what_the_host_maps_under_the_prefix_no_more_and_no_less()
    {
        await using var h = await ToolsHost.StartAsync();
        var mapped = h.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(ToolPaths.Prefix))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!)))
            .OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        var listed = ToolPaths.RawDoors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList();
        Assert.Equal(listed, mapped);
        Assert.All(ToolPaths.RawDoors, d => Assert.Equal(DoorProof.Bearer, d.Proof));
    }

    [Fact]
    public async Task What_the_prefix_does_not_map_is_not_found()
    {
        await using var h = await ToolsHost.StartAsync();
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await h.SendAsync(HttpMethod.Post, ToolPaths.Prefix, "{}")).Status);          // the tools door of JulOS itself is not built yet (docs/ON-BASE.md)
    }
}
