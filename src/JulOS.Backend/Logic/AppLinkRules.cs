using System.Security.Cryptography;
using System.Text;

namespace JulOS.Backend.Logic;

/// <summary>
/// Was eine App beim Verbinden vorschlaegt (GET /connect, docs/SCOPE-HUB.md Teil e). Origin: Schema, Host und Port der Rueckkehr-Adresse, alle anderen Adressen haben denselben. Name: die Angabe der App
/// (kann fehlen; dann steht der Ursprung als Name). Want: die gewuenschten Rechte (ai, signin, notify, bindings). NewKey (newKey=1): ein neuer Schluessel auch dann, wenn der Ursprung schon einen gueltigen hat (CONTRACT-03).
/// </summary>
public sealed record AppLinkRequest(string? GivenName, string Return, string Origin, string State, string Challenge, string[] Want,
    string? SigninRedirect, string? SigninPostLogout, string? SigninBackchannel, string[]? SigninRoles, bool NewKey = false)
{
    public bool WantsSignIn => Want.Contains("signin") && SigninRedirect is not null;

    /// <summary>Der Name fuer die Eintraege: die Angabe der App, sonst der Host.</summary>
    public string Name => GivenName ?? (Uri.TryCreate(Origin, UriKind.Absolute, out var u) ? u.Authority : Origin);
}

/// <summary>
/// Die reinen Regeln fuer das Verbinden einer App durch einmaliges Anmelden: Eingaben pruefen (ein Ursprung fuer alle Adressen, https, kein Fragment, state, Herausforderung, Rollen), den Code und den
/// Verifier. Ohne Datenbank und Netz, einzeln pruefbar. Adressen und Rollen pruefen die vorhandenen Regeln der Anmelde-Zentrale (<see cref="OidcRules"/>), hier wird nichts davon nachgebaut.
/// </summary>
public static class AppLinkRules
{
    /// <summary>So lange gilt der Code (60 Sekunden, wie ein Code der Anmelde-Zentrale).</summary>
    public static readonly TimeSpan CodeLifetime = OidcRules.CodeLifetime;
    /// <summary>So lange bleibt eine Zeile des Codes stehen, damit eine zweite Vorlage noch als Wiederverwendung erkannt wird.</summary>
    public static readonly TimeSpan CodeRetention = TimeSpan.FromMinutes(10);

    public static string NewCode() => OidcRules.NewCode();

    /// <summary>
    /// "https://host:port" einer geprueften Adresse, klein geschrieben, Standardport weggelassen, der Host in Punycode (<see cref="Uri.IdnHost"/>): ein kyrillisches "a" steht als xn--... da und gleicht
    /// nie dem lateinischen. null, wenn es keine gueltige absolute Adresse ist.
    /// </summary>
    public static string? OriginOf(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Host.Length == 0) return null;
        var host = u.HostNameType == UriHostNameType.IPv6 ? "[" + u.IdnHost.Trim('[', ']') + "]" : u.IdnHost;
        return $"{u.Scheme}://{host}{(u.IsDefaultPort ? "" : ":" + u.Port)}".ToLowerInvariant();
    }

    /// <summary>
    /// Sieht ein Name nach dem Internet aus? Ein Name mit einem einzigen Teil ("ai", der Name eines Containers) oder auf .local, .lan, .internal, .localhost, .home.arpa, .docker nicht. Nur eine Hilfe beim Eintragen einer inneren
    /// http-Adresse; entschieden wird bei jedem Aufruf nach der Namensaufloesung (<see cref="JulOS.Backend.Services.OidcHttp.InnerAllowed"/>).
    /// </summary>
    public static bool IsPublicLookingName(string host)
    {
        var h = host.TrimEnd('.').ToLowerInvariant();
        if (!h.Contains('.')) return false;
        return !new[] { ".local", ".lan", ".internal", ".localhost", ".home.arpa", ".docker" }.Any(h.EndsWith);
    }

    /// <summary>Pfad und Suchteil der Rueckkehr-Adresse (zum Anzeigen unter dem Ursprung).</summary>
    public static string ReturnPath(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.PathAndQuery : "";

    /// <summary>Der Verifier (RFC 7636): 22 bis 128 Zeichen aus A-Z a-z 0-9 . _ ~ -.</summary>
    public static bool TokenShape(string? s) => s is { Length: >= 22 and <= 128 } && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '-');

    /// <summary>state: 22 bis 128 Zeichen, base64 und base64url (A-Z a-z 0-9 . _ ~ + / = -); im Rueckweg wird er kodiert.</summary>
    public static bool StateShape(string? s) => s is { Length: >= 22 and <= 128 } && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '+' or '/' or '=' or '-');

    /// <summary>Gehoert der Verifier zur Herausforderung (nur S256)? Form geprueft, Vergleich in konstanter Zeit.</summary>
    public static bool VerifierMatches(string? verifier, string challenge)
    {
        if (!TokenShape(verifier)) return false;
        var a = Encoding.ASCII.GetBytes(OidcRules.S256(verifier!));
        var b = Encoding.ASCII.GetBytes(challenge);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>Die Rechte, die eine Anfrage nennen darf (ihre Namen gehoeren dem Gewaehrer; das sind die von JulOS).</summary>
    public static readonly string[] KnownScopes = ["ai", "signin", "notify", "bindings", "tools"];

    /// <summary>
    /// Prueft die Angaben der App. Gibt die Anfrage oder einen Fehlertext (deutsch, fuer die Seite). Nichts davon wird abgerufen. want: mindestens ein bekanntes Recht, Unbekanntes wird uebergangen.
    /// Wer signin will, braucht signin_redirect und signin_roles; ohne signin zaehlen die signin_*-Angaben nicht. Die Adresse fuer das Abmelden im Hintergrund prueft zusaetzlich die Anmelde-Zentrale
    /// mit ihrer Richtlinie (<see cref="OidcRules.BackchannelProblem"/>).
    /// </summary>
    public static (AppLinkRequest? Request, string? Error) Check(string? app, string? ret, string? want, string? state, string? challenge, string? challengeMethod,
        string? signinRedirect, string? signinPostLogout, string? signinBackchannel, string? signinRoles, string? newKey = null)
    {
        if (newKey is not null && newKey != "1") return (null, "newKey: nur der Wert 1 ist erlaubt");
        var name = Blank(app);
        if (name is not null && OidcRules.NameProblem(name) is { } np) return (null, "app: " + np);
        if (ret is null) return (null, "return fehlt.");
        if (OidcRules.UriProblem(ret) is { } rp) return (null, "return: " + rp);
        var origin = OriginOf(ret)!;
        if (!StateShape(state)) return (null, "state: 22 bis 128 Zeichen (A-Z a-z 0-9 . _ ~ + / = -).");
        if (!OidcRules.ChallengeOk(challenge)) return (null, "code_challenge: fehlt oder keine S256-Herausforderung (43 Zeichen, base64url).");
        if (challengeMethod != "S256") return (null, "code_challenge_method: nur S256.");
        var wanted = (want ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(KnownScopes.Contains).Distinct().ToArray();
        if (wanted.Length == 0) return (null, "want: mindestens eines von ai, signin, notify, bindings, tools.");

        string? redirect = Blank(signinRedirect), post = Blank(signinPostLogout), back = Blank(signinBackchannel), rolesText = Blank(signinRoles);
        string[]? roles = null;
        if (wanted.Contains("signin"))
        {
            if (redirect is null) return (null, "signin_redirect fehlt (want enthält signin).");
            foreach (var (label, value) in new[] { ("signin_redirect", redirect), ("signin_post_logout", post), ("signin_backchannel_logout", back) })
            {
                if (value is null) continue;
                if (OidcRules.UriProblem(value) is { } p) return (null, label + ": " + p);
                if (OriginOf(value) != origin) return (null, label + ": nicht derselbe Ursprung wie return (" + origin + ").");
            }
            roles = (rolesText ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (OidcRules.RolesProblem(roles) is { } rp2) return (null, "signin_roles: " + rp2);
        }
        else redirect = post = back = null;
        return (new AppLinkRequest(name, ret, origin, state!, challenge!, wanted, redirect, post, back, roles, newKey == "1"), null);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
