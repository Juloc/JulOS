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

    public static async Task LinkAsAiAppAsync(IServiceProvider services, Guid aiAppId, CancellationToken ct = default)
    {
        var config = new AiLinkConfig(AiOrigin, null, false, "placeholder", DateTimeOffset.UtcNow);
        await services.GetRequiredService<InstanceSettings>().SetAsync(AiLinkService.SettingKey, JsonSerializer.Serialize(config, AiLinkJson.Default.AiLinkConfig), ct);
        await services.GetRequiredService<AppLinkStore>().SaveAsync(AiOrigin, "KI-App", aiAppId, null, AiOrigin + "/return", null, ct);
    }
}
