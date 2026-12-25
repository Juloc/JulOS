using Base.Web;

namespace JulOS.Google;

/// <summary>One interface (API) of Google an app needs switched on in the owner's project: its name at Google, the text key of its name in words and the page that switches it on.</summary>
public sealed record GoogleInterface(string Api, string NameKey, string Address)
{
    private const string Prefix = "google.api.";

    /// <summary>The last word of <see cref="NameKey"/> (<c>drive</c>), for the texts of this app's own keys.</summary>
    public string Word => NameKey[Prefix.Length..];

    /// <summary>One of base's list (decision 1058 there): its name and its addresses come from there.</summary>
    public static GoogleInterface Of(GoogleApi api) => new(api.Id, api.NameKey, GoogleApis.EnableUrl(api, null));
}

/// <summary>
/// The ONE place that says which app needs which interface of Google (decision 158). Read from the apps' own code: Calendar asks the calendar scopes, To-Do the tasks scope, Files (<c>drive.readonly</c>) Drive, Health the
/// Google Health interface. An app that is not here shows nothing: JulOS does not guess.
/// </summary>
public static class GoogleInterfaces
{
    // base's list has no Health interface, so its entry stands here
    private static readonly GoogleInterface Health = new("health.googleapis.com", "google.api.health", "https://console.cloud.google.com/apis/library/health.googleapis.com");

    private static readonly (string App, GoogleInterface Interface)[] Map =
    [
        ("calendar", GoogleInterface.Of(GoogleApis.Calendar)),
        ("todo", GoogleInterface.Of(GoogleApis.Tasks)),
        ("files", GoogleInterface.Of(GoogleApis.Drive)),
        ("health", Health),
    ];

    public static IReadOnlyList<GoogleInterface> All { get; } = [.. Map.Select(m => m.Interface)];

    public static GoogleInterface? For(string? app) => Map.FirstOrDefault(m => m.App == app).Interface;
}
