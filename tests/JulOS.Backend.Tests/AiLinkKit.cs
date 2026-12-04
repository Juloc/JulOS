using System.Runtime.CompilerServices;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Frontend.Link;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Backend.Tests;

/// <summary>
/// Makes an app key "the AI app's key" the way the tool doors check it (docs/TOOL-STATEMENTS.md): JulOS is linked to the AI app (the setting ai.link names its public address), and the key's app link carries that same
/// origin. Test values only (an address under example.com, a placeholder for the sealed key that no test opens).
/// </summary>
internal static class AiLinkKit
{
    public const string AiOrigin = "https://ai.example.com";

    private static readonly ConditionalWeakTable<IServiceProvider, StrongBox<(Guid Id, string Key)>> Shared = new();

    /// <summary>
    /// The one AI app of a test server: an app key with the scopes tools and statements, owned by <paramref name="owner"/>, linked as the AI app. There is only one AI app (the link's origin is unique), so every test that needs "the key of the AI app"
    /// asks for the same one; a second person's client is a row in mcp_clients that belongs to that key (the way the AI app's own clients do), not a second key.
    /// </summary>
    public static async Task<(Guid Id, string Key)> SharedAiAppAsync(IServiceProvider services, Guid owner, CancellationToken ct = default)
    {
        if (Shared.TryGetValue(services, out var have)) return have.Value;
        var store = services.GetRequiredService<AiAppStore>();
        var (app, key) = await store.CreateAsync("KI-App " + Guid.NewGuid().ToString("N")[..6], ["tools", "statements"], ct);
        await store.SetOwnerAsync(app!.Id, owner, ct);
        await LinkAsAiAppAsync(services, app.Id, ct);
        Shared.Add(services, new StrongBox<(Guid, string)>((app.Id, key!)));
        return (app.Id, key!);
    }

    /// <summary>
    /// For tests that only want to know whether a key is valid, active and has the scope tools (a probe at the tool door): the door lets in only the AI app's key, so the link of the AI app is pointed at the origin of the app that owns this key
    /// (a setting only: no row changes). An unknown key is left alone (the door says 401 to it).
    /// </summary>
    public static async Task PointAiLinkAtKeyAsync(IServiceProvider services, string key, CancellationToken ct = default)
    {
        if (await services.GetRequiredService<AiAppStore>().FindByKeyAsync(key, ct) is not { } app) return;
        if (await services.GetRequiredService<AppLinkStore>().FindByAiAppAsync(app.Id, ct) is not { } link) return;
        var config = new AiLinkConfig(link.Origin, null, false, "placeholder", DateTimeOffset.UtcNow);
        await services.GetRequiredService<InstanceSettings>().SetAsync(AiLinkService.SettingKey, JsonSerializer.Serialize(config, AiLinkJson.Default.AiLinkConfig), ct);
    }

    public static async Task LinkAsAiAppAsync(IServiceProvider services, Guid aiAppId, CancellationToken ct = default)
    {
        var config = new AiLinkConfig(AiOrigin, null, false, "placeholder", DateTimeOffset.UtcNow);
        await services.GetRequiredService<InstanceSettings>().SetAsync(AiLinkService.SettingKey, JsonSerializer.Serialize(config, AiLinkJson.Default.AiLinkConfig), ct);
        await services.GetRequiredService<AppLinkStore>().SaveAsync(AiOrigin, "KI-App", aiAppId, null, AiOrigin + "/return", null, ct);
    }
}
