using System.Text.RegularExpressions;
using Base.Ui;
using JulOS.Tests.Store;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests;

/// <summary>Every event JulOS can write into the security history has words in German and English; the history never shows a code (I18N-01). The base tests its own events the same way.</summary>
public class AuditTextTests
{
    private static string Source([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src"));

    [Fact]
    public async Task Every_event_the_code_can_write_has_a_text()
    {
        var events = new HashSet<string>(StringComparer.Ordinal) { "confirm_mode.set" };          // carried over from an older install by the import
        var unnamed = new List<string>();
        var files = Directory.EnumerateFiles(Source(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).ToDictionary(f => f, File.ReadAllText);
        // the events that are named by a constant, by "Class.Name" and, inside their own file, by the name alone
        var named_ = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (file, code) in files)
            foreach (var part in Regex.Split(code, @"(?=\bclass \w+)"))
                if (Regex.Match(part, @"^class (\w+)") is { Success: true } type)
                    foreach (Match line in Regex.Matches(part, @"const string [^;]*;"))
                        foreach (Match c in Regex.Matches(line.Value, @"(\w+) = ""([a-z_]+(?:\.[a-z_]+)+)"""))
                            named_[type.Groups[1].Value + "." + c.Groups[1].Value] = named_[file + ":" + c.Groups[1].Value] = c.Groups[2].Value;
        foreach (var (file, code) in files)
        {
            foreach (Match m in Regex.Matches(code, @"const string \w*Event\w* = ""([a-z_.]+)""")) events.Add(m.Groups[1].Value);
            // a call that writes: its own text up to the end of the statement
            foreach (Match m in Regex.Matches(code, @"(?<!Task )\baudit\.AddAsync\([^;]*;"))
            {
                var named = Regex.Matches(m.Value, @"""([a-z_]+(?:\.[a-z_]+)+|logout)""").Select(x => x.Groups[1].Value).ToList();
                if (m.Value.Contains("\"store.\" + kind", StringComparison.Ordinal)) named.AddRange(["store.install", "store.connect"]);          // the one name that is put together (StoreStarter)
                foreach (Match id in Regex.Matches(m.Value, @"(?<![\w""])(?:([A-Z]\w*)\.)?([A-Z]\w*)\b"))
                    if (named_.TryGetValue(id.Groups[1].Success ? id.Groups[1].Value + "." + id.Groups[2].Value : file + ":" + id.Groups[2].Value, out var value)) named.Add(value);
                events.UnionWith(named);
                if (named.Count == 0 && !Regex.IsMatch(m.Value, @"\bevt\b|Event\b|entry\.Item1")) unnamed.Add(Path.GetFileName(file) + ": " + m.Value);
            }
        }
        Assert.True(events.Count > 40, "the events of the code were not found");
        Assert.True(unnamed.Count == 0, "an event this test cannot read:\n" + string.Join("\n", unnamed));
        await using var h = await StoreHost.StartAsync();
        var catalog = h.Links.Centre.Kit.App.Services.GetRequiredService<TextCatalog>();
        var missing = (from language in new[] { "de", "en" }
                       from e in events.Order()
                       where !catalog.For(language).Has("history." + e)
                       select language + " history." + e).ToList();
        Assert.True(missing.Count == 0, "events without a text:\n" + string.Join("\n", missing));
    }
}
