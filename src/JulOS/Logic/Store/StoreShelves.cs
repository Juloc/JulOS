using JulOS.Links;

namespace JulOS.Store;

/// <summary>Which one key an app of the store gets, as its state asks (decision 149).</summary>
public enum AppKey { None, Progress, Install, Connect, Update, Open }

/// <summary>Whether an app is worth the hero of the store: new in the store, or its newest version just came.</summary>
public enum AppNews { None, New, Updated }

/// <summary>A department of the store: <see cref="Kind"/> is <c>own</c> (the app family), <c>source</c> (the apps a source's owner made himself; <see cref="Name"/> is the source's name from the data) or <c>world</c> (every other app of a source).</summary>
public sealed record Department(string Kind, string? Name, IReadOnlyList<StoreApp> Apps);

/// <summary>The pure rules of the store's list (decision 149): departments, the search and the categories, the one key of an app and what is new. No database, no network.</summary>
public static class StoreShelves
{
    /// <summary>How long an app counts as new in the store, or as just updated.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromDays(14);

    /// <summary>The hosts where many people publish: the owner is the first part of the path, not the host.</summary>
    private static readonly string[] SharedHosts = ["github.com", "gitlab.com", "codeberg.org", "bitbucket.org"];

    /// <summary>Who an https address belongs to: the host, on a shared code host the host and the first part of the path (a project page under <c>github.io</c> and a raw file count as the same account); null for anything else.</summary>
    public static string? OwnerOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (host.EndsWith(".github.io", StringComparison.Ordinal)) return "github.com/" + host[..^".github.io".Length];
        if (host == "raw.githubusercontent.com") host = "github.com";
        if (!SharedHosts.Contains(host)) return host.Length > 0 ? host : null;
        var first = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is null ? null : host + "/" + first.ToLowerInvariant();
    }

    public static bool SameOwner(string? a, string? b) => OwnerOf(a) is { } owner && owner == OwnerOf(b);

    /// <summary>The departments in the order they stand: the family's apps, one per source whose app's homepage belongs to the owner of the source's address (by name), then all the rest; an empty one is left out. Without the source's name or address an app of a source is one of the rest: never guessed.</summary>
    public static IReadOnlyList<Department> Departments(IEnumerable<StoreApp> apps)
    {
        var all = apps.ToList();
        static string? SourceOf(StoreApp a) => a.Foreign && a.About?.Source is { } name && SameOwner(a.Homepage, a.About.SourceUrl) ? name : null;
        var departments = new List<Department> { new("own", null, [.. all.Where(a => !a.Foreign)]) };
        departments.AddRange(all.Where(a => SourceOf(a) is not null).GroupBy(a => SourceOf(a)!).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => new Department("source", g.Key, [.. g])));
        departments.Add(new("world", null, [.. all.Where(a => a.Foreign && SourceOf(a) is null)]));
        return [.. departments.Where(d => d.Apps.Count > 0)];
    }

    /// <summary>Whether an app passes the search (its name, id, words, category and source, any case) and the chosen categories (none chosen: all).</summary>
    public static bool Matches(StoreApp a, string search, IReadOnlyCollection<string> categories)
    {
        if (categories.Count > 0 && (a.Category is null || !categories.Contains(StoreCategories.Key(a.Category), StringComparer.OrdinalIgnoreCase))) return false;
        if (search.Length == 0) return true;
        string?[] words = [a.Label, a.Labels?.De, a.Labels?.En, a.Id, a.Summary?.De, a.Summary?.En, a.About?.Description?.De, a.About?.Description?.En, a.About?.Source, .. a.Category is null ? [] : StoreCategories.Words(a.Category)];
        return words.Any(w => w?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Whether the store has a newer version than the one that runs: both are versions and the store's is higher. Never for a system app (the store does not roll those out) nor for one the docker app blocks.</summary>
    public static bool UpdateReady(bool installed, bool system, string? blocked, string? running, string? version) =>
        installed && !system && blocked is null or "installed" && BaseVersions.Compare(version, running) > 0;

    public static bool UpdateReady(StoreApp a) => UpdateReady(a.Installed, a.System, a.Blocked, a.About?.RunningVersion, a.Version);

    /// <summary>The one key of an app: the running job; else Install (none when the docker app blocks it); for an installed one Update, else Open, else Connect while no link names a family app. Everything else stands in the app's "⋮".</summary>
    public static AppKey Key(StoreApp a) =>
        a.LastState == "running" && a.LastInstall is not null ? AppKey.Progress
        : !a.Installed ? a.Blocked is null ? AppKey.Install : AppKey.None
        : UpdateReady(a) ? AppKey.Update
        : a.OpenAt is not null ? AppKey.Open
        : !a.Linked && !a.Foreign && StoreRules.Connectable(a.Id) ? AppKey.Connect
        : AppKey.None;

    /// <summary>New in the store, or else just updated, by the days the docker app says; without them neither.</summary>
    public static AppNews News(AppAbout? about, DateTimeOffset now)
    {
        bool Recent(DateTimeOffset? at) => at is { } day && now - day <= Fresh && day - now <= TimeSpan.FromDays(2);
        return Recent(about?.AddedAt) ? AppNews.New : Recent(about?.UpdatedAt) ? AppNews.Updated : AppNews.None;
    }

    /// <summary>The colour of an app's banner: one of the eight category colours, the same for the same category (else the same app) at every visit.</summary>
    public static int Tone(string? category, string app) => (category is null ? app : StoreCategories.Key(category)).ToLowerInvariant().Sum(c => c) % 8;
}
