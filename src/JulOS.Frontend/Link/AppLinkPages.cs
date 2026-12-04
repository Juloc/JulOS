using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Oidc;
using static JulOS.Frontend.Oidc.OidcPages;

namespace JulOS.Frontend.Link;

/// <summary>
/// Die Seiten zum Verbinden einer App (GET /connect): auf dem Server gebaut, alles Fremde HTML-kodiert, Skript nur aus der eigenen Adresse (CSP, /apps-link.js). Der Ursprung der App steht gross
/// da: der Name ist nur, was die App von sich behauptet. Deutsch oder Englisch nach Accept-Language wie die Seiten der Anmelde-Zentrale.
/// </summary>
internal static class AppLinkPages
{
    public static IResult BadRequest(HttpRequest r, string detail) =>
        Html(400, T(r, "App verbinden nicht möglich", "Cannot link the app"),
            $"<h1>{E(T(r, "App verbinden nicht möglich", "Cannot link the app"))}</h1><p>{E(T(r, "Die Anfrage der App ist nicht in Ordnung:", "The request of the app is not valid:"))}</p><p class=\"msg\">{E(detail)}</p>");

    public static IResult OwnerOnly(HttpRequest r) =>
        Html(403, T(r, "Nur der Eigentümer", "Owner only"),
            $"<h1>{E(T(r, "Nur der Eigentümer", "Owner only"))}</h1><p>{E(T(r, "Nur der Eigentümer von JulOS verbindet Apps. Bitte melde dich mit seinem Konto an.", "Only the owner of JulOS links apps. Please sign in with that account."))}</p>");

    /// <summary>Die Freigabe mit dem zweiten Faktor fehlt: nur die Frage nach dem Code (das Skript schickt sie an /api/auth/step-up und laedt die Seite neu).</summary>
    public static IResult NeedStepUp(HttpRequest r, string origin)
    {
        var title = T(r, "Mit dem zweiten Faktor bestätigen", "Confirm with your second factor");
        return Html(200, title, $@"<h1>{E(title)}</h1>
<p class=""link-origin"">{E(origin)}</p>
<p class=""hint"">{E(T(r, "Eine App möchte sich mit JulOS verbinden. Bestätige zuerst mit dem Code aus der Authenticator-App (oder einem Wiederherstellungscode).", "An app wants to link with JulOS. First confirm with the code from your authenticator app (or a recovery code)."))}</p>
<form id=""linkStepUp"" data-lang=""{(OidcPages.English(r) ? "en" : "de")}"" autocomplete=""off"">
<label>{E(T(r, "Code", "Code"))}<input id=""c"" name=""code"" inputmode=""numeric"" autocomplete=""one-time-code"" required></label>
<p id=""msg"" class=""msg"" role=""alert""></p>
<button type=""submit"" class=""primary"">{E(T(r, "Bestätigen", "Confirm"))}</button>
</form>
<script src=""/apps-link.js""></script>", head: "<link rel=\"stylesheet\" href=\"/apps-link.css\">");
    }

    private static string Hidden(string name, string? value) => value is null ? "" : $"<input type=\"hidden\" name=\"{E(name)}\" value=\"{E(value)}\">";

    public static IResult Consent(HttpRequest r, AppLinkRequest req, AppLink? existing, string[]? keptScopes, bool offerSignIn, bool signInUnavailable, bool offerPrivate, bool aiLinked, string formToken)
    {
        var title = T(r, "App verbinden", "Link an app");
        var hidden = Hidden("form_token", formToken) + Hidden("app", req.GivenName) + Hidden("return", req.Return) + Hidden("want", string.Join(",", req.Want)) + Hidden("state", req.State) + Hidden("code_challenge", req.Challenge)
            + Hidden("code_challenge_method", "S256") + Hidden("newKey", req.NewKey ? "1" : null)
            + Hidden("signin_redirect", req.SigninRedirect) + Hidden("signin_post_logout", req.SigninPostLogout) + Hidden("signin_backchannel_logout", req.SigninBackchannel)
            + Hidden("signin_roles", req.SigninRoles is null ? null : string.Join(",", req.SigninRoles));
        var again = existing is not null;
        // Beim erneuten Verbinden: die Rechte danach (die bisherigen plus die gewuenschten, nie weniger) und ob der Schluessel bleibt (nur Text, CONTRACT-03)
        var union = keptScopes is null || req.NewKey ? req.Want : [.. keptScopes.Concat(req.Want).Distinct()];      // newKey=1 begrenzt die Rechte auf diese Anfrage
        var keyText = keptScopes is not null && !req.NewKey ? T(r, "Der Schlüssel der App bleibt, wenn sie ihn mit dem alten Schlüssel zurückfordert; sonst bekommt sie einen neuen.", "The app's key stays if the app proves it with the old key; otherwise it gets a new one.") : T(r, "Die App bekommt einen neuen Schlüssel; der alte gilt dann nicht mehr.", "The app gets a new key; the old one stops working.");
        var note = again ? $"<p class=\"link-note\">{E(T(r, $"Diese Adresse ist schon verbunden („{existing!.Name}“). Rechte danach: {string.Join(", ", union)} (es wird nichts weniger). ", $"This address is already linked (“{existing!.Name}”). Scopes afterwards: {string.Join(", ", union)} (nothing is reduced). ") + keyText)}</p>" : "";

        // Meldungen der App (Teil d): nur wenn die App das Recht will; dann vorab angehakt. Die Person waehlt spaeter je App, ob sie ueber JulOS oder von der App selbst kommen.
        // Meldungen gehen an Personen mit einer Rolle in der App, also braucht der Haken die Anmeldung ueber JulOS (sie wird mit angehakt); verlangt die App keine, gibt es den Haken nicht
        var notifyBox = !req.Want.Contains("notify") ? ""
            : req.WantsSignIn
                ? $@"<label class=""link-check""><input type=""checkbox"" name=""notify"" checked> <span>{E(T(r, "Meldungen der App", "Messages from the app"))}<small>{E(T(r, "Die App darf Personen mit einer Rolle in ihr eine Meldung schicken (höchstens 5 pro Person und Stunde). Das braucht die Anmeldung über JulOS (Rollen): sie wird mit angehakt. Jede Person wählt in den Einstellungen, ob die Meldungen über JulOS oder von der App selbst kommen.", "The app may send a message to people who hold a role in it (at most 5 per person and hour). This needs signing in through JulOS (roles): it is ticked with it. Each person chooses in the settings whether the messages come through JulOS or from the app itself."))}</small></span></label>"
                : $@"<label class=""link-check off""><input type=""checkbox"" disabled> <span>{E(T(r, "Meldungen der App", "Messages from the app"))}<small>{E(T(r, "nicht möglich: die App verlangt keine Anmeldung über JulOS, und ohne sie gibt es keine Rollen, an die eine Meldung gehen könnte", "not possible: the app does not ask for signing in through JulOS, and without it there are no roles to send a message to"))}</small></span></label>";
        // Werkzeuge fuer KI-Agenten (A5): nur wenn die App das Recht will; dann vorab angehakt (die Person kann es abwaehlen)
        var toolsBox = req.Want.Contains("tools")
            ? $@"<label class=""link-check""><input type=""checkbox"" name=""tools"" checked> <span>{E(T(r, "Werkzeuge für KI-Agenten (über die KI-App)", "Tools for AI agents (through the AI app)"))}<small>{E(T(r, "Die KI-App darf die Werkzeuge von JulOS für ihre KI-Clients aufrufen. Jeder Client beginnt ohne Zugriff auf einen Host; du erhöhst die Stufe unter Einstellungen, Zugänge für KI-Agenten.", "The AI app may call JulOS's tools for its AI clients. Every client starts with no access to any host; you raise the level under Settings, Access for AI agents."))}</small></span></label>"
            : "";
        // KI (A6): die KI laeuft nur ueber die KI-App; der Haken legt dort den Eintrag der App an (mit den Grenzen unten). Ohne verbundene KI-App gibt es ihn nicht, nur den Hinweis, wenn die App KI will.
        var aiBox = aiLinked
            ? $@"<label class=""link-check""><input type=""checkbox"" name=""ai""{(req.Want.Contains("ai") ? " checked" : "")}> <span>{E(T(r, "KI über die KI-App", "AI through the AI app"))}<small>{E(T(r, "Die App bekommt dort einen Eintrag mit eigenem Schlüssel und den Grenzen unten. Du kannst das später in der KI-App ändern.", "The app gets an entry there with a key of its own and the limits below. You can change this later in the AI app."))}</small></span></label>"
            : req.Want.Contains("ai") ? $"<p class=\"hint\">{E(T(r, "Die App möchte KI. Verbinde zuerst die KI-App (Einstellungen, KI), dann noch einmal.", "The app wants AI. Link the AI app first (Settings, AI), then try again."))}</p>" : "";
        var limits = aiLinked
            ? $@"<fieldset id=""linkLimits""><legend>{E(T(r, "Grenzen der KI (Tokens, leer: keine)", "AI limits (tokens, empty: none)"))}</legend>
<div class=""link-two""><label>{E(T(r, "pro Tag", "per day"))}<input name=""daily"" inputmode=""numeric"" value=""{AppLinkService.DefaultDaily}""></label>
<label>{E(T(r, "pro Monat", "per month"))}<input name=""monthly"" inputmode=""numeric"" value=""{AppLinkService.DefaultMonthly}""></label></div>
</fieldset>"
            : "";
        var signIn = offerSignIn
            ? $@"<label class=""link-check""><input type=""checkbox"" name=""signin"" checked> <span>{E(T(r, "Anmelden mit JulOS", "Sign in with JulOS"))}<small>{E(T(r, "Rollen, die die App kennt: ", "Roles the app knows: "))}{E(string.Join(", ", req.SigninRoles ?? []))}. {E(T(r, "Wer welche Rolle bekommt, legst du danach in Einstellungen, Sicherheit fest.", "You decide who gets which role afterwards in Settings, Security."))}</small></span></label>"
            : signInUnavailable ? $"<p class=\"hint\">{E(T(r, "Die App möchte Anmeldung über JulOS. Sie ist nicht eingerichtet (Einstellungen, Sicherheit, öffentliche Adresse).", "The app wants sign-in through JulOS. It is not set up (Settings, Security, public address)."))}</p>" : "";
        var local = offerPrivate
            ? $@"<label class=""link-check""><input type=""checkbox"" name=""private""> <span>{E(T(r, "App im lokalen Netz", "App on the local network"))}<small>{E(T(r, "Die Adresse zum Abmelden liegt im lokalen Netz. Nur ankreuzen, wenn die App wirklich bei dir zu Hause läuft; sonst lehnt JulOS die Adresse ab. Standard: aus.", "The sign-out address is on the local network. Tick only if the app really runs at your place; otherwise JulOS refuses the address. Default: off."))}</small></span></label>"
            : "";
        var replace = existing is { ReturnUri.Length: > 0 } && existing.ReturnUri != req.Return
            ? $@"<label class=""link-check""><input type=""checkbox"" name=""replace_return""> <span>{E(T(r, "Rückkehr-Adresse ersetzen", "Replace the return address"))}<small>{E(T(r, $"Die App war mit {AppLinkRules.ReturnPath(existing.ReturnUri)} verbunden, jetzt will sie {AppLinkRules.ReturnPath(req.Return)}. Nur ankreuzen, wenn du das erwartest.", $"The app was connected with {AppLinkRules.ReturnPath(existing.ReturnUri)}, now it wants {AppLinkRules.ReturnPath(req.Return)}. Tick only if you expect this."))}</small></span></label>"
            : "";
        var body = $@"<h1>{E(title)}</h1>
<p class=""link-origin"">{E(req.Origin)}</p>
<p class=""link-path"">{E(T(r, "Rückkehr-Adresse: ", "Return address: "))}<code>{E(AppLinkRules.ReturnPath(req.Return))}</code></p>
<p class=""hint"">{E(req.GivenName is null ? T(r, "Die App nennt keinen Namen. Verlass dich auf die Adresse oben.", "The app gives no name. Trust the address above.") : T(r, $"Name, wie ihn die App angibt: „{req.GivenName}“. Das ist nur ihre Angabe; verlass dich auf die Adresse oben.", $"Name as given by the app: “{req.GivenName}”. That is only its claim; trust the address above."))}</p>
{note}
<form id=""linkForm"" data-return=""{E(req.Return)}"" data-lang=""{(OidcPages.English(r) ? "en" : "de")}"" autocomplete=""off"">{hidden}
<fieldset><legend>{E(T(r, "Was die App darf", "What the app may do"))}</legend>
{aiBox}
{signIn}
{toolsBox}
{notifyBox}
<label class=""link-check off""><input type=""checkbox"" disabled> <span>{E(T(r, "Verbindungen", "Bindings"))}<small>{E(T(r, "kommt später", "coming later"))}</small></span></label>
{local}
{replace}
</fieldset>
{limits}
<p id=""msg"" class=""msg"" role=""alert""></p>
<div class=""link-buttons""><button type=""submit"" class=""primary"" data-action=""link"">{E(again ? T(r, "Neu verbinden", "Link again") : T(r, "Verbinden", "Link"))}</button> <button type=""button"" data-action=""deny"">{E(T(r, "Abbrechen", "Cancel"))}</button></div>
</form>
<script src=""/apps-link.js""></script>";
        return Html(200, title, body, head: "<link rel=\"stylesheet\" href=\"/apps-link.css\">");
    }
}
