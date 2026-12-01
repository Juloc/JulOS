using System.Security.Cryptography;
using System.Text;

namespace JulOS.Backend.Logic;

/// <summary>Was eine App beim Verbinden vorschlaegt (GET /apps/link, docs/SCOPE-HUB.md Teil e). Origin: Schema, Host und Port der Rueckkehr-Adresse, alle anderen Adressen haben denselben.</summary>
public sealed record AppLinkRequest(string Name, string Return, string Origin, string State, string Challenge,
    string? OidcRedirect, string? OidcPostLogout, string? OidcBackchannel, string[]? OidcRoles)
{
    public bool WantsSignIn => OidcRedirect is not null;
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

    /// <summary>"https://host:port" (klein geschrieben, Standardport weggelassen) einer geprueften Adresse; null, wenn sie keine gueltige absolute Adresse ist.</summary>
    public static string? OriginOf(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Host.Length > 0 ? $"{u.Scheme}://{u.Authority}".ToLowerInvariant() : null;

    /// <summary>state und Verifier: 22 bis 128 Zeichen aus A-Z a-z 0-9 . _ ~ - (Zeichen ohne Sonderbedeutung in Adressen).</summary>
    public static bool TokenShape(string? s) => s is { Length: >= 22 and <= 128 } && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '-');

    /// <summary>Gehoert der Verifier zur Herausforderung (nur S256)? Form geprueft, Vergleich in konstanter Zeit.</summary>
    public static bool VerifierMatches(string? verifier, string challenge)
    {
        if (!TokenShape(verifier)) return false;
        var a = Encoding.ASCII.GetBytes(OidcRules.S256(verifier!));
        var b = Encoding.ASCII.GetBytes(challenge);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>
    /// Prueft die Angaben der App. Gibt die Anfrage oder einen Fehlertext (deutsch, fuer die Seite). Nichts davon wird abgerufen. oidc_* gehoert zusammen: ohne Rueckkehr-Adresse der Anmeldung
    /// oder ohne Rollen gilt es nicht. Die Adresse fuer das Abmelden im Hintergrund prueft zusaetzlich die Anmelde-Zentrale mit ihrer Richtlinie (<see cref="OidcRules.BackchannelProblem"/>).
    /// </summary>
    public static (AppLinkRequest? Request, string? Error) Check(string? name, string? ret, string? state, string? challenge, string? challengeMethod,
        string? oidcRedirect, string? oidcPostLogout, string? oidcBackchannel, string? oidcRoles)
    {
        if (OidcRules.NameProblem(name) is { } np) return (null, "name: " + np);
        if (ret is null) return (null, "return fehlt.");
        if (OidcRules.UriProblem(ret) is { } rp) return (null, "return: " + rp);
        var origin = OriginOf(ret)!;
        if (!TokenShape(state)) return (null, "state: 22 bis 128 Zeichen (A-Z a-z 0-9 . _ ~ -).");
        if (!OidcRules.ChallengeOk(challenge)) return (null, "code_challenge: fehlt oder keine S256-Herausforderung (43 Zeichen, base64url).");
        if (challengeMethod is not null && challengeMethod != "S256") return (null, "code_challenge_method: nur S256.");

        string? redirect = Blank(oidcRedirect), post = Blank(oidcPostLogout), back = Blank(oidcBackchannel), rolesText = Blank(oidcRoles);
        if (redirect is null && (post is not null || back is not null || rolesText is not null)) return (null, "oidc_redirect fehlt (die oidc_*-Angaben gehören zusammen).");
        string[]? roles = null;
        if (redirect is not null)
        {
            foreach (var (label, value) in new[] { ("oidc_redirect", redirect), ("oidc_post_logout", post), ("oidc_backchannel_logout", back) })
            {
                if (value is null) continue;
                if (OidcRules.UriProblem(value) is { } p) return (null, label + ": " + p);
                if (OriginOf(value) != origin) return (null, label + ": nicht derselbe Ursprung wie return (" + origin + ").");
            }
            roles = (rolesText ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (OidcRules.RolesProblem(roles) is { } rp2) return (null, "oidc_roles: " + rp2);
        }
        return (new AppLinkRequest(name!.Trim(), ret, origin, state!, challenge!, redirect, post, back, roles), null);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
