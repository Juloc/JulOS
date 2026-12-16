using System.Net;
using Base.Web.Settings;

namespace JulOS.Setup;

/// <summary>
/// The pure rules of the guided setup of JulOS (decision 135): the setting that remembers the owner's choice of address, the two ways to the address, what the setup hands to Caddy and which DNS providers Caddy's setup door really takes. No database, no network (TEST-01).
/// </summary>
public static class SetupRules
{
    /// <summary>The instance setting that says how the owner chose to reach JulOS: <see cref="Home"/> or <see cref="Domain"/> (OPS-03).</summary>
    public const string AddressKey = "setup.address";

    /// <summary>The mark of an install that had people before the guided setup came (migration 024, decision 136): no step of the guided setup applies to it.</summary>
    public const string BeforeGuidedKey = "setup.before_guided";
    public const string Home = "home", Domain = "domain";

    /// <summary>The domain the owner handed to Caddy in the guide: told apart from a setup Caddy holds for another domain (decision 135).</summary>
    public const string DomainKey = "setup.domain";

    public static SettingRule DomainRule => SettingRule.Text(DomainKey, SettingScope.Instance, 253);

    public static SettingRule AddressRule => SettingRule.OneOf(AddressKey, SettingScope.Instance, Home, Domain);

    /// <summary>The names the first setup hands to Caddy, the same three routes the start package makes at home (<c>deploy/start/get.sh</c>, label and upstream).</summary>
    public static readonly IReadOnlyList<SetupNameInput> Names = [new("os", "julos:8080", false), new("docker", "docker-app:8080", false), new("caddy", "caddy-app:8080", false)];

    /// <summary>
    /// The DNS providers the setup door takes: Caddy's door says <c>provider_unsupported</c> for every kind but netcup (Caddy 1.0.0-dev.14, <c>SetupRules.Supported</c>), so only netcup is listed. Each has the members of its token as Caddy names them. A new provider
    /// is a line here and its texts (<c>start.addr.token.&lt;kind&gt;.*</c>) once Caddy's list grows; the page shows what stands here and nothing else.
    /// </summary>
    public static readonly IReadOnlyList<DnsProvider> Providers = [new("netcup", ["customer_number", "api_key", "api_password"])];

    public static DnsProvider? ProviderOf(string? kind) => Providers.FirstOrDefault(p => p.Kind == kind);

    /// <summary>
    /// Whether an address of the centre is a real domain of the owner (a name with a dot that is neither <c>.local</c> nor <c>localhost</c> nor an IP address): a JulOS that already runs there has done the step "address" without the guide.
    /// </summary>
    public static bool IsRealDomain(string? issuer)
    {
        if (issuer is null || !Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.IdnHost.ToLowerInvariant();
        return host.Contains('.') && !host.EndsWith(".local", StringComparison.Ordinal) && !host.EndsWith(".localhost", StringComparison.Ordinal) && !IPAddress.TryParse(host.Trim('[', ']'), out _);
    }

    /// <summary>What the page reads of a domain as the owner typed it: lower case, no scheme, no path; null when it is not a plain name (Caddy checks it again).</summary>
    public static string? CleanDomain(string? text)
    {
        var domain = (text ?? "").Trim().ToLowerInvariant();
        if (domain.StartsWith("https://", StringComparison.Ordinal)) domain = domain["https://".Length..];
        domain = domain.TrimEnd('/');
        return domain.Length is > 3 and <= 253 && domain.Contains('.') && domain.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.') && !domain.StartsWith('.') && !domain.EndsWith('.') ? domain : null;
    }

    /// <summary>The state of one row of the live status (DNS, certificate, address) from the words of Caddy for every name: all good is done, one failed is failed, else it runs.</summary>
    public static string RowState(IEnumerable<string> words, string good, params string[] bad)
    {
        var all = words.ToList();
        if (all.Count > 0 && all.All(w => w == good)) return "done";
        return all.Any(w => bad.Contains(w)) ? "failed" : "run";
    }
}

/// <summary>A DNS provider the setup door takes, with the names of the members of its token (the form shows one field for each).</summary>
public sealed record DnsProvider(string Kind, IReadOnlyList<string> Token);
