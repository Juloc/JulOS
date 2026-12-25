namespace JulOS.Google;

/// <summary>One interface (API) of Google an app needs switched on in the owner's project: its name at Google and the word the texts are keyed by.</summary>
public sealed record GoogleInterface(string Api, string Word)
{
    /// <summary>The page of Google's console where it is switched on.</summary>
    public string Address => "https://console.cloud.google.com/apis/library/" + Api;
}

/// <summary>
/// The ONE place that says which app needs which interface of Google (decision 158). Read from the apps' own code: Calendar asks the calendar scopes, To-Do the tasks scope, Files (<c>drive.readonly</c>) Drive, Health the
/// Google Health interface. An app that is not here shows nothing: JulOS does not guess.
/// </summary>
public static class GoogleInterfaces
{
    private static readonly (string App, GoogleInterface Interface)[] Map =
    [
        ("calendar", new("calendar-json.googleapis.com", "calendar")),
        ("todo", new("tasks.googleapis.com", "tasks")),
        ("files", new("drive.googleapis.com", "drive")),
        ("health", new("health.googleapis.com", "health")),
    ];

    public static IReadOnlyList<GoogleInterface> All { get; } = [.. Map.Select(m => m.Interface)];

    public static GoogleInterface? For(string? app) => Map.FirstOrDefault(m => m.App == app).Interface;
}
