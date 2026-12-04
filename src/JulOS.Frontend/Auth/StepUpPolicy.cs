namespace JulOS.Frontend.Auth;

/// <summary>
/// Welche Wege eine frische Freigabe mit dem zweiten Faktor verlangen (docs/SECURITY-REVIEW.md, F-04): alles, was Hosts oder Dateien aendert, den Zugang zu Agenten, das Konto
/// und die Sicherheits-Einstellungen selbst. Die Tabelle steht an einer Stelle und der Server prueft sie in <see cref="ApiGuard"/> vor dem Weg, nicht der Browser.
/// Lesen und reine Anzeigen fehlen mit Absicht. Bei Dateien und Aktionen reicht der erste Schritt (<c>prepare</c>): ohne ihn gibt es keine Bestaetigung fuer den zweiten.
/// Die zweistufige Bestaetigung bleibt davon unberuehrt (sie beweist Absicht, die Freigabe beweist, wer fragt).
/// </summary>
internal static class StepUpPolicy
{
    public const string Code = "step_up_required";

    // "*" passt auf genau ein Segment, "**" am Ende auf alles Weitere
    private static readonly (string Method, string Path)[] Rules =
    [
        ("POST", "api/hosts/*/actions/prepare"),
        ("POST", "api/files/remote/prepare"),
        ("PUT", "api/hosts/*/agent/control"),
        ("POST", "api/hosts/*/agent/code"),
        ("POST", "api/hosts/*/agent/update"),
        ("PUT", "api/hosts/*/agent/auto-update"),
        ("DELETE", "api/hosts/*/agent"),
        ("PUT", "api/hosts/*/login"),
        ("DELETE", "api/hosts/*/login"),
        ("POST", "api/auth/password"),
        ("POST", "api/auth/totp/begin"),
        // Passkeys: einen neuen anlegen (begin; finish ist an dessen Herausforderung gebunden) und einen entfernen. Umbenennen aendert nichts an der Sicherheit.
        ("POST", "api/auth/passkeys/register/begin"),
        ("DELETE", "api/auth/passkeys/*"),
        ("PUT", "api/security/**"),
        ("POST", "api/security/**"),
        ("DELETE", "api/security/**"),
        // Verbundene Apps: die KI-App verbinden und trennen, die Schluessel der Apps sperren, entfernen und ihre Rechte aendern
        ("PUT", "api/ai/**"),
        ("POST", "api/ai/**"),
        ("DELETE", "api/ai/**"),
        // Zugang fuer KI-Agenten: Schalter, Zugaenge, Hosts und Stufen aendern (das Werkzeug-Tor, api/tools/v1, geht nie hierher: es hat keine Sitzung)
        ("PUT", "api/mcp/**"),
        ("POST", "api/mcp/**"),
        ("DELETE", "api/mcp/**"),
    ];

    // Die Vorschau der Zielhosts aendert nichts und braucht keine Freigabe; das Ende des Teilens eines Terminals mit einem KI-Agenten muss sofort gehen (docs/MCP-TERMINAL.md)
    // Approvals of agents (docs/TOOL-STATEMENTS.md): deny and "stop trusting" are the safe direction and go at once; Allow asks for the second factor itself and only for dangerous tools (the handler consumes it after every other check, so a wrong tap costs none)
    private static readonly (string Method, string Path)[] Exempt = [("POST", "api/security/hosts/preview"), ("DELETE", "api/mcp/terminals/*"),
        ("POST", "api/mcp/approvals/*/approve"), ("POST", "api/mcp/approvals/*/deny"), ("DELETE", "api/mcp/clients/*/trusted")];

    /// <summary>
    /// Wege, die die Freigabe auch dann verlangen, wenn der Schalter "zweiter Faktor fuer Aktionen" aus ist: die Verwaltung der Anmelde-Zentrale (Apps, Geheimnisse, Rueckkehr-Adressen, Rollen).
    /// Der Eigentuemer ist in jeder App admin; mit einem gestohlenen Cookie ohne diese Sperre liesse sich eine App umbiegen und dort als admin anmelden.
    /// Ebenso das Anlegen und Entfernen von Passkeys: ein neuer Passkey ist ein Zugang, der ein gestohlenes Cookie ueberlebt.
    /// Ebenso der Schalter der Module am Server (Punkt 14): ein eingeschaltetes Modul liest Dateien und Dienste oder aendert DNS-Eintraege.
    /// Ebenso das Teilen eines Terminals mit einem KI-Agenten (docs/MCP-TERMINAL.md): der Agent tippt dann in einer Shell.
    /// </summary>
    public static bool Always(string method, PathString path) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && Requires(method, path)
        && (path.Value ?? "").Trim('/') is var p && (p.StartsWith("api/security/oidc", StringComparison.OrdinalIgnoreCase) || p.StartsWith("api/auth/passkeys/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("api/security/modules/", StringComparison.OrdinalIgnoreCase)
            || (HttpMethods.IsPut(method) && p.StartsWith("api/ai/apps/", StringComparison.OrdinalIgnoreCase) && p.Split('/').Length == 4) || /* the scopes of a key, apps.install among them (SCOPE-HUB 5.2 install link) */ (HttpMethods.IsPost(method) && p.Equals("api/mcp/terminals", StringComparison.OrdinalIgnoreCase)));

    public static bool Requires(string method, PathString path)
    {
        var segments = (path.Value ?? "").Trim('/').Split('/');
        foreach (var (m, pattern) in Exempt)
            if (string.Equals(m, method, StringComparison.OrdinalIgnoreCase) && Matches(pattern.Split('/'), segments)) return false;
        foreach (var (m, pattern) in Rules)
            if (string.Equals(m, method, StringComparison.OrdinalIgnoreCase) && Matches(pattern.Split('/'), segments)) return true;
        return false;
    }

    private static bool Matches(string[] pattern, string[] segments)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == "**") return segments.Length >= i;
            if (i >= segments.Length || (pattern[i] != "*" && !string.Equals(pattern[i], segments[i], StringComparison.OrdinalIgnoreCase))) return false;
        }
        return segments.Length == pattern.Length;
    }
}
