# Scope, milestone 2: the hub

One page, in the style of [SCOPE.md](SCOPE.md). Written 2026-11-29 from the owner's plan ("Priority 1 is the hub for apps and AI agents"). Milestone 1 (the Remote module, release 1.0) is not closed yet: the owner's phone pass is [PHONE-PASS-1.0.md](archive/PHONE-PASS-1.0.md). The hub work runs next to it; it does not wait for it, and it does not change what milestone 1 promises.

The long-term picture is in [BASE.md](archive/BASE.md) ("JulOS is the hub: the sign-in, the access to AI, the home of all apps"). This page says what is open now and in which order. Sizes are rough: S = a day or less, M = a few days, L = a week or more.

## Goal

The apps of the family and the AI agents of the owner use JulOS as their one hub, **in daily use, not only in tests**:

1. An app (the calendar first) gets answers from an AI through JulOS, with a key, a budget and a limit that the owner set.
2. An agent such as Claude Code reads the hosts, asks for actions, and the owner approves each one on the phone.
3. A person signs in once at JulOS and is signed in in the apps.
4. An app can tell the owner something through JulOS (a push message).

## Done when all of this works

1. **AI for apps (a):** the owner switched AI on, signed in the ChatGPT account through the Codex bridge, the self-test is green, the calendar has its own key, and the calendar's step M5 ran against this hub (a real answer, usage counted in Settings, a stop at the budget). The base's shared AI client works against the same hub.
2. **MCP stage 2 (b):** an agent proposes a host action, the owner gets a push message, taps *Erlauben* with the second factor on the phone, the action runs, the agent reads the result. Released.
3. **MCP stage 3 (b):** has a reviewed plan and the owner's go. (Building it is not part of "done" for this milestone unless the owner says so.)
4. **Sign-in centre (c):** reviewed, announced as released, and one real app (`pages`) signs people in through it, with sign-out everywhere, on the owner's own installation.
5. **`notify` (d):** only after the owner's go: an app pushes a message to one person through JulOS, within the limits, with the app name in front.
6. Every part that changed behaviour has its README and `docs/` page updated in the same commit (rule 8 of CLAUDE.md), and the pages that said "built on a branch" say the truth ([AI-GATEWAY.md](archive/AI-GATEWAY.md), [MCP.md](MCP.md)).

## Out of scope for this milestone

- Tools and MCP **inside** the AI gateway (an app's request stays text in, text out), a chat window in JulOS, stored conversations, embeddings, image generation ([AI-GATEWAY.md](archive/AI-GATEWAY.md), "What is deliberately missing"). *(Since A6, 2026-12-02: this lives in the `ai` app, no longer in JulOS; see [AI-GATEWAY.md](archive/AI-GATEWAY.md).)*
- Passkey or Google sign-in **at the apps** and the invitation link for more people (own items; [SIGN-IN.md](SIGN-IN.md), "Adding more people").
- The app registry, tiles and adoption of apps (stage 1 and 2 of the app contract in the base: `docs/CONTRACT.md`); the hub's actions on apps (stage 3 of that contract).
- MCP pairing by code (1b), graphical sessions for agents (screen capture), files and Proxmox depth for agents.
- Anything for which the owner has not given a go in this file.

## Rules for this milestone

1. **One part at a time**, in the order below; the base works at the same time on H2 and later H5, in its own repository.
2. **Nothing opens to the internet without a session or a key**, and a key opens exactly one path (today `/api/tools/v1`, `/api/apps/notify`, the connect paths; the gateway `/api/ai/v1` and `/api/mcp/v1` moved to the `ai` app in A6; a new one only after review).
3. **Real before done:** each part is called done after a real try on the owner's installation, not after tests alone. Say what was not tried.
4. **The owner types every key and password himself.** An agent never sees an app key or a ChatGPT sign-in.

## The parts

### (a) AI access for apps, really usable (priority 1)

| | |
|---|---|
| **Built** | The whole gateway, **released** in 0.25.0; the Codex bridge in its own container with the self-test, released in 0.33.0 ([AI-GATEWAY.md](archive/AI-GATEWAY.md), [CODEX-SIDECAR.md](archive/CODEX-SIDECAR.md)). Settings, *KI*: switch, providers, apps with key, budget, rate limit, allowed models, usage. The API `/api/ai/v1` (`models`, `chat`, `usage`) with the error shape `{error:{code,message,scope,resetsAt}}`. Counting per app, day, month and model. | *(Since A6, 2026-12-02: this lives in the `ai` app, no longer in JulOS; see [AI-GATEWAY.md](archive/AI-GATEWAY.md).)*
| **Missing** | A **real try**: a real ChatGPT sign-in, the real `codex app-server` and the real API providers were never run. Likely small fixes after the first real call. The base's shared AI client (H2) is being built on the AI-only key; a first test of it against this hub is part of this. The owner decided on 2026-11-30: one key per app with scopes, and counting and limits per person through an optional `X-AI-Person` label ([AI-GATEWAY.md](archive/AI-GATEWAY.md), "Owner decisions"); being built, not released. |
| **Owner does** | The steps in the German guide below; then gives the calendar its address and key. |
| **Size** | S for JulOS (fixes after the real try), the work of the owner is about 20 minutes. |

#### Anleitung für den Besitzer: KI für Apps einschalten (auf Deutsch)

Die Wörter in Anführungszeichen stehen genauso in JulOS. Jede Änderung verlangt „Mit dem zweiten Faktor bestätigen“: halte die Authenticator-App bereit. Du tippst alle Schlüssel und Anmeldungen selbst; gib sie nie einem Agenten oder in einen Chat.

**Vorher:** JulOS läuft ab Version 0.33.0 (besser die neueste) mit dem Compose-Aufbau, der den Dienst `codex` neben JulOS startet. Du bist angemeldet.

1. **Fenster öffnen.** *Einstellungen*, Abschnitt *KI*, Zeile *KI-Zugang*, Knopf *Öffnen*. Das Fenster heißt „KI-Zugang“.
2. **Einschalten.** Häkchen bei „KI-Zugang einschalten“. Darunter steht dann „Eingeschaltet. Apps mit Schlüssel können die erlaubten Anbieter nutzen.“ Solange es aus ist, läuft nichts und Apps bekommen keine Antwort.
3. **ChatGPT verbinden (Codex-Brücke).** Im Abschnitt „Anbieter“ bei „ChatGPT-Konto (Codex-Brücke)“ den Knopf *Einschalten*.
   - Erwartet: „Läuft im eigenen Container (Codex …), getrennt von den Daten von JulOS.“
   - Steht dort „Der Codex-Container antwortet nicht. Läuft der Dienst codex neben JulOS?“: starte den Dienst `codex` (`docker compose ps`, dann `docker compose up -d codex`) und lade die Seite neu.
4. **Anmelden (Geräte-Code).** Knopf *Mit ChatGPT anmelden*. JulOS zeigt zwei Schritte: „1. Öffne diese Adresse und melde dich bei ChatGPT an:“ (die Adresse gehört zu OpenAI, öffne sie in deinem Browser) und „2. Gib dort diesen Code ein:“. Du meldest dich dort selbst an; kein Passwort geht durch JulOS. Der Code gilt nur kurz („Der Code gilt bis etwa …“). Bei „Die Anmeldung ist fehlgeschlagen“ oder „Der Code ist abgelaufen“: noch einmal. Erwartet: Status „Bereit“ und eine Zeile „Tarif …: … verbraucht“.
5. **Selbsttest.** Knopf *Selbsttest jetzt*. Erwartet: „Selbsttest grün (…): Der Container sieht nichts von JulOS. Für Apps freigegeben.“
   - Nur mit grünem Ergebnis (höchstens 36 Stunden alt) bedient die Brücke Apps; JulOS wiederholt den Test täglich.
   - Steht dort „Selbsttest rot“ mit einer Zeile wie „Der Container sieht Daten von JulOS“: **nicht weitermachen**, die Brücke bleibt aus; sag es dem JulOS-Chef.
6. **Optional: OpenAI oder Anthropic.** Bei „OpenAI (API-Schlüssel)“ oder „Anthropic (API-Schlüssel)“ den Schlüssel von der Seite des Anbieters in das Feld „API-Schlüssel“ einfügen („Schlüssel hier einfügen“), *Speichern*, dann *Testen*. Erwartet: „Der Anbieter antwortet (n Modelle).“, danach *Einschalten*. Der Schlüssel wird verschlüsselt gespeichert und nie wieder angezeigt. Steht dort „Schlüssel speichern ist aus: JULOS_SECRET_KEY setzen …“, fehlt dem Server sein Schlüssel; zuerst das beheben. Achtung: API-Anfragen kosten Geld beim Anbieter, die Codex-Brücke zählt gegen deinen ChatGPT-Tarif.
7. **Standardmodell.** Weiter oben „Standardmodell“ ein Modell aus der Liste wählen. Das bekommt eine App, wenn sie „default“ schickt (der Kalender tut das).
8. **App anlegen.** Im Abschnitt „Apps“ *App hinzufügen*:
   - „Name der App“: zum Beispiel `calendar`.
   - „Erlaubte Anbieter“: nur den Haken, den die App braucht (zuerst das ChatGPT-Konto).
   - „Nur diese Modelle (optional)“: leer lassen (alle Modelle der angehakten Anbieter) oder Einträge wie `openai/gpt-4.1`, durch Komma getrennt.
   - „Tagesbudget (Tokens)“ und „Monatsbudget (Tokens)“: vorgeschlagen sind `200k` und `2M`; das Tagesbudget darf nicht größer sein als das Monatsbudget; leer heißt ohne Grenze. Bei 80 % kommt ein Hinweis, bei 100 % lehnt JulOS ab. Tag und Monat zählen in UTC.
   - „Anfragen pro Minute“: vorgeschlagen 30 (erlaubt 1 bis 600).
   - „Darf Bilder senden“: aus lassen (die Codex-Brücke nimmt keine Bilder).
   - *App anlegen*, mit dem zweiten Faktor bestätigen.
9. **Schlüssel kopieren.** JulOS zeigt „Der Schlüssel dieser App. Er wird nur jetzt angezeigt …“ und darunter „Adresse von JulOS für die App:“. Beides mit *Kopieren* sichern (Passwortmanager), dann „Ich habe ihn kopiert“. Verloren? *Neuer Schlüssel* macht einen neuen, der alte gilt sofort nicht mehr.
10. **An die App übergeben.** In den Einstellungen der App (beim Kalender: die Stelle für die Adresse des KI-Zugangs) die Adresse und den Schlüssel selbst eintragen. Mehr braucht die App nicht. Die Adresse muss von der App aus erreichbar sein.
11. **Prüfen.** Eine Aktion der App auslösen, die KI braucht. Im Fenster „KI-Zugang“ stehen bei der App die Balken „Heute“ und „Monat“, und unter „Verbrauch der letzten 7 Tage“ erscheint die erste Zeile. Bleibt es leer, schau in das Protokoll der App; die Fehlercodes stehen in [AI-GATEWAY.md](archive/AI-GATEWAY.md) (zum Beispiel `ai_disabled` = Schalter aus, `provider_unverified` = Selbsttest nicht grün, `budget_exceeded` = Budget verbraucht).
12. **Später.** Pro App: *Ändern* (Budget, Modelle), *Sperren* (sofort), *Neuer Schlüssel*, *Löschen*.

### (b) MCP stage 2 and stage 3

| | |
|---|---|
| **Built** | **Stage 1** (read, seven host tools) and the **shared terminal** (four terminal tools) are released in 0.34.0 ([MCP.md](MCP.md), [MCP-TERMINAL.md](archive/MCP-TERMINAL.md)). **Stage 2** is built on the branch `claude/mcp-stufe-2-d721bf` (2026-11-26, 8 commits): level *Vorschlagen*, tools `action_propose`, `action_state`, `logs_read`, push message that ignores quiet hours, approval sheet, routes `approve` (second factor) and `deny`, migration 030, tests ([MCP-PHASE2.md](archive/MCP-PHASE2.md)). |
| **Missing, stage 2** | **Finish and merge (waits until part a is done):** the branch is 129 commits behind `main` and a trial merge conflicts in 14 files (the MCP tools file, push payload, step-up policy, the language files, the service worker, README and two docs). After the merge: the backend tests of the branch, `deploy/dev/e2e.sh` (never run for it), the security review entry, a real try with push on the phone and a real Claude Code, then a release. |
| **Missing, stage 3** | Everything. It is a plan: free commands on a host through a new helper verb with a fixed argument list; modes "ask", "safe auto" (a short checked list) and a time-boxed release; root only one command at a time. It shares its design with the assistant's phase 2 and **needs its own security review before any code** ([MCP.md](MCP.md), "Phase 3"). Pairing by code (1b) is separate and later. |
| **Owner does** | Gives the go for the merge; on the phone: approves or denies the first real proposals and tells what was unclear. For stage 3: decides if it is wanted now, and which commands may run without asking. |
| **Size** | Stage 2 merge and release: M. Stage 3: L, plus a review. |

### (c) Release the sign-in centre (OIDC)

| | |
|---|---|
| **Built** | The whole provider is in `main` and in the images since 0.25.0 (authorization code with PKCE only, ES256, back-channel logout, roles per app, rotation of keys, settings *Sicherheit*, *Anmelde-Zentrale*, apps inside a JulOS window). Tested against Microsoft's `AddOpenIdConnect` handler and in a first trial with the start app of the shared base ([SIGN-IN.md](SIGN-IN.md)). The changelog still calls it "not released" on purpose: it waits for a second review and a real trial. |
| **Missing** | (1) The **review by a second pair of eyes**, starting with the seven points of "What a security review should look at first" in [SIGN-IN.md](SIGN-IN.md). (2) The **real trial with `pages`**: the `pages` repository has no sign-in through the hub yet (the base's part for it is described in the base's `docs/SIGN-IN-WITH-HUB.md`); it has to be added there, registered in the sign-in centre, and run once through sign-in, role, sign-out and block, on the owner's installation with real addresses, not `localhost`. (3) The words "not released" in README, `docs/SIGN-IN.md`, `docs/SECURITY.md` and `docs/ARCHITECTURE.md` and the changelog entry, once (1) and (2) are done. |
| **Owner does** | Registers `pages` in *Einstellungen*, *Sicherheit*, *Anmelde-Zentrale* (return address, back-channel address, roles), keeps the shown secret for the app (typed in by him), gives himself the role, and signs in and out. Decides who may read the review. Adding more people needs the invitation link, which is **not built** (today: `dotnet JulOS.dll user add NAME` in a terminal). |
| **Size** | M (review and fixes, the `pages` side, the trial); the owner's part about an hour. |

### (d) `notify` for apps (built 2026-12-02, owner's go)

| | |
|---|---|
| **Built** | Not built. JulOS already sends push messages to the owner (alerts, the message list, *Erledigt*; [PUSH.md](archive/PUSH.md)). The plan for apps is stage 3 of the app contract in the base repository (`docs/CONTRACT.md`, "Push"); the base builds the **outbox** on the app's side (H5, after H2). |
| **Missing** | The JulOS side: a new key class (the app key with scope `notify`; then an app key opened only `/api/ai/v1`), the route, the rules, a place in the audit, the route-list test, a review. It also depends on (c): `audience` names people by their hub identity and roles per app. |
| **Owner does** | Gives the go (or not), and decides the open questions below. |
| **Size** | M for JulOS (S for the route itself, the rest is the key class, the review and the tests). |

**As built (2026-12-02).** `POST /api/apps/notify` exists as proposed below, with these decisions and details:

- **Key and scope:** the app key with the scope `notify` (a tick on the connect page, pre-ticked when the app asks with `want=notify`; a connect with only this tick is allowed). Because messages go to people who hold a role in the app, the tick **brings the sign-in through JulOS with it** (ticked automatically, enforced by the server); an app that asks for `notify` without `signin` and an address gets no tick and a refusal. Without the scope 403 `scope_missing`; wrong keys: the same lockout per address as the AI API (`AiGateway.AuthenticateAsync(scope: "notify")`); a blocked key 403 `app_disabled`. Errors have the AI gateway's shape `{error:{code,message}}`. Only the POST is exempt from the session rule in `ApiGuard`; `GET` and `PUT /api/apps/notify...` are the person's settings and need a session.
- **Audience:** `{person}` is the hub `sub` (the user id), `{role}` a role name. Both reach only people who hold a role **in this app** (`oidc_roles` of the app's sign-in client; an app linked without sign-in cannot get the scope any more). At most 50 people per call.
- **Limits:** 20 calls per app and hour (429 `rate_limited`), 5 messages per person **and app** and hour (that person's result is `limit`; counted per app so one chatty app cannot silence the others), the same `dedupe` per app and audience dropped for 30 minutes (`dropped: "duplicate"`, not counted; the key is recorded only after a delivery to at least one person or a person's own choice or quiet hours, so a 429 or `no_recipient` does not burn it; at most 2000 keys per app, expired ones purged on every call; kept in memory, a restart forgets it), quiet hours of the person, checked before the person's limit (`quiet`: dropped, not counted, not held back; the app may send again later). The 30 push messages per person and hour of [PUSH.md](archive/PUSH.md) still apply (`limit`).
- **Message:** title up to 60 and body up to 200 characters, plain text; `href` relative (`/path`, no `//`, no scheme, no spaces), joined with the origin registered for the app, no redirect followed. The app name (up to 40 characters) is put in front of the title. On the device the service worker shows it as plain text and opens the address on tap.
- **The person's choice per app:** *über JulOS* (default) or *von der App selbst* (the app's own installed web app). With "app" JulOS sends nothing to that person and answers their part with `delivered: "app"`, so the app pushes itself. Settings, *Push-Meldungen*, section *Meldungen von Apps* (phone and desktop): the apps with `notify` and the choice, saved at once (`GET /api/apps/notify`, `PUT /api/apps/notify/{app}`).
- **Answer:** `{results: [{person, delivered}], dropped?}` with `delivered` one of `hub`, `app`, `quiet`, `limit`, `none` (no device), `failed`.
- **Audit:** one line per message sent or dropped in the security history (`app.notify`, user `app:<name>`, result and audience, never the text).
- **Not built:** a bell entry for app messages (they only come as push), holding messages over quiet hours, a delivery receipt from the device.
- **Tests:** `AppNotifyTests` (scope and message checks, role only in this app, limits and dedupe, quiet hours, the choice, the audit), `AppLinkTests` (the tick), the route-list test.

**Original proposal** (from the base's draft), kept for reference:

```
POST /api/apps/notify
Authorization: Bearer <app key with scope notify>

{ "kind": "reminder", "title": "Water the plants", "body": "Due today",
  "href": "/t/7", "audience": { "person": "<hub user id>" }, "dedupe": "plants-2026-11-23" }
```

- `audience` is `{person}` or `{role}` and only reaches people who hold a role in **this** app; never everyone, never the people of another app.
- Plain text only: title up to 60, body up to 200 characters; `href` relative, joined by JulOS with the address registered for the app; no redirect followed.
- Limits: 20 messages per app and hour, 5 per person and hour; the same `dedupe` is dropped for 30 minutes; the person's quiet hours apply (a proposal of MCP is different: there the owner is waiting).
- JulOS puts the app's name in front of the title, so no app can pass as JulOS. Nothing private in a message (rule of [PUSH.md](archive/PUSH.md)).
- The call needs no session and no cookie, so it is a **new exception** to "every API needs a session" next to the other doors with a key (`/api/tools/v1`; the gateway doors moved to the `ai` app in A6), with the same guards: a key that opens only this path, wrong keys limited per address before the key is compared, an entry in the audit for each message sent or dropped (never the text), an entry in the route-list test.

Questions for the owner: (1) is `notify` wanted now, or only after the first apps run on the hub? (2) decided 2026-11-30: one key per app with scopes. (3) may an app write to the owner only, or also to other people with a role?

### (e) Connect an app by signing in once (owner, 2026-11-30)

The owner wants no key pasting. In an app he types only the JulOS address, signs in once as admin, ticks what the app may do, and the app is connected: its app key with scopes and, if ticked, its client in the sign-in centre (later `notify` through the same key). Way (b) of his wish first; apps from the JulOS store connecting by themselves (way a) builds on this later. Pasting by hand stays as the fallback.

**One protocol for the family** (agreed with the base chief, 2026-12-01): the same *connect* serves app to hub and app to app. JulOS is the first granter. The base builds both halves (asking and granting) for its apps. Shaped like the OAuth code flow with PKCE and the issuer in the answer (RFC 9207). The app fetches with a code (the owner's choice); keys never pass through the browser, and the granter never calls out to the asking app.

1. **Start.** (Optional `newKey=1` forces a new key with only this grant's scopes; any other value is a 400.) The asking app sends the browser to `GET {granter}/connect?app=<display name>&return=<URL>&want=<scope,scope>&state=<22–128 chars>&code_challenge=<base64url SHA-256 of the verifier>&code_challenge_method=S256`.
   - A granter may define extras; others ignore unknown ones. The JulOS hub's extras are `signin_redirect`, `signin_post_logout`, `signin_backchannel_logout` and `signin_roles=<role,role>`.
   - `return` and every `signin_*` address share **one origin**, `https` (plain `http` only for `127.0.0.1` and `localhost`), no fragment. The verifier is 22 to 128 characters.
   - Bad parameters show an error page at the granter, never a redirect to an unchecked `return`.
2. **Consent.** At JulOS: an admin session with a fresh second factor. The page shows:
   - the asking app's **origin**, large;
   - the scopes to adjust: `ai`; `signin` with the proposed roles; `tools` (A5, off by default: the AI app may call JulOS's tool door for its AI clients, [MCP.md](MCP.md)); `notify` and `bindings` greyed until built;
   - the budget defaults;
   - when the back-channel address is on the local network, the tick "App on the local network" with its explanation ([SIGN-IN.md](SIGN-IN.md); off by default);
   - the display name, if given, marked as given by the app.

   The Allow button (*Verbinden*) is a form of JulOS's own page with its own form token. If an app with that origin exists, connecting again updates that one entry (the key stays, see CONTRACT-03 below) instead of adding a second entry. JulOS fetches nothing from the app.
3. **Back.** The browser returns to `return?code=<one-time code>&state=<state>&iss=<granter origin>`, or with *Abbrechen* to `return?error=access_denied&state=<state>&iss=<granter origin>`. The code is random, kept only as a hash, valid 60 seconds, usable once, and bound to the challenge and to `return`.
4. **Asking side** (the base's half): `state` and the verifier are kept on the app's server, bound to the person's session, used once, and valid 10 minutes. The app checks `iss` against the granter it sent the person to, so a code is never sent to the wrong granter. The exchange runs only if `state`, `iss` and the session all match.
5. **Exchange,** server to server: `POST {granter}/api/connect/token` with JSON `{code, code_verifier, return}`.
   - It answers once with `200 {appId, scopes, key, base, signin: {issuer, clientId, clientSecret} | null}` (the exchange may carry the optional field `keyKeep=1` (JSON or form; any other value is a 400) **and** `Authorization: Bearer <the app's live key>`; only then, with a live link and no `newKey`, the hub keeps the key and answers `keyKept: true` without `key`. Without the marker, or with a missing, wrong, revoked or foreign key as proof, a fresh key is made as before (CONTRACT-03: base <= 1.4 keeps working). `ai` follows the same proof and sends `ai.key` whenever the app has no live AI key from the hub, `ai.keyKept: true` only with a kept main key. `base` is the granter's public API base; extra fields may follow and are ignored when unknown.
   - A wrong verifier, an expired code or a second use fails with `400 invalid_grant`, and a second use also revokes what the code created. A bad body fails with `400 invalid_request`.
   - Wrong tries are limited per address before anything is compared (`429 rate_limited` with `Retry-After`), like wrong app keys.
   - There is one app key; no separate "hub key".
6. **Inner address.** The app's server may not reach the granter's public address (same Docker host, hairpin NAT). The app keeps an optional inner address on its own side for server calls. The browser and all checks above use public addresses only, and JulOS returns no inner address.
7. **Unlink:** `DELETE {granter}/api/connect/me` with `Authorization: Bearer <key>` gives `204` and revokes the key and, at JulOS, the app's sign-in client (its sessions get a logout token), with an audit entry. A wrong key gets `401 invalid_key`. The app forgets its keys in any case.
8. **Errors** have the AI gateway's shape `{error:{code,message}}`. Scope names belong to the granter; the hub's are `signin`, `notify`, `bindings`, `tools` (`ai` was a scope until A6; it now only means "the app gets an entry in the ai app").

Security: `/api/connect/token` and `DELETE /api/connect/me` are new paths without a session, next to the other doors with a key, guarded by the code and verifier or by the key. They need entries in the route-list test, an audit entry for each connect, re-connect, unlink and failed exchange (never a key or a code), and a review. The same design can later serve the MCP pairing (phase 1b in [MCP.md](MCP.md)).

**As built (2026-12-01; on a branch, not released).** `GET /connect`, `POST /connect` (the page's own Verbinden or Abbrechen, sent by the page's script because a form could not follow a redirect to another origin under `form-action 'self'`; own origin, `X-JulOS`, a one-time form token of the session, the owner, the second factor used up, everything checked again), `POST /api/connect/token` and `DELETE /api/connect/me`, with the audit events `app.connect`, `app.reconnect`, `app.connect.done`, `app.connect.failed` and `app.unconnect`. Details that the text above leaves open:
- `want` takes the scopes `ai`, `signin`, `notify`, `bindings`, `tools` (unknown ones are ignored, at least one known is required); `code_challenge_method=S256` is required; `app` (the display name) is optional, without it the host stands in. The `signin_*` fields count only when `want` has `signin`, and then `signin_redirect` and `signin_roles` are required.
- The answer is `{appId, scopes, key, base, signin}`. **`key` is always there**, also when only sign-in was ticked: the app needs it to unlink itself. The key carries the granted scopes (`ai`, `signin`; migration 036 adds `signin` to the allowed ones); the AI gateway still demands `ai` (a sign-in-only key gets `403 scope_missing` there). **`base` is the bare public origin** (the configured public address of the sign-in centre, otherwise the address of the page, for example `https://hub.example.com`); the client adds its own paths (`/api/ai/v1`, `/api/connect/me`). `scopes` lists what was granted; `signin` is null when not ticked.
- Errors use `{error:{code,message}}`: `invalid_grant`, `invalid_request` (a bad body; it does not count against the limit), `rate_limited` (with `Retry-After`; 20 wrong tries a minute per address, a limiter of its own, checked before anything is compared), `invalid_key` on DELETE (the AI gateway's own check and limit; a key without `ai` may still unlink).
- A wrong verifier or `return` uses the code up (as `/oidc/token`). A second presentation of a *redeemed* code revokes what it created **only with proof** (verifier and `return` both match, so it is a real replay by the holder); otherwise it is a plain `invalid_grant` and nothing is revoked. Unlinking blocks and renews the key and disables the sign-in client with an unknown secret and logout tokens; the entries stay visible and blocked with their roles and usage, and connecting again revives them. `DELETE /api/connect/me` also works for a blocked app (it only takes power away).
- **The page shows the whole `return` address** (path and query in smaller text under the large origin). The origin is built from the punycode host (`Uri.IdnHost`), so a look-alike letter shows as `xn--...` and is never equal to the Latin one; the unique index is on that form. A known origin with a **different return address** is refused unless the owner ticks "Replace the return address" on the page (the page says what it was and what it is now).
- **Connect always uses up the second factor** (also with a minutes window), and the cheap checks come first (server secret, sign-in centre set up, at least one scope), so a refused request does not cost the code.
- **Reconnecting** (CONTRACT-03, 2026-12-04) **can keep the key**: an origin that already has a live key (link not revoked, key active) keeps it, with its hash and record, only if the exchange has `keyKeep=1` and the live key as Bearer proof (decided at the exchange, so a lost answer never leaves the app with a dead key) and the start has no `newKey=1`. Scopes are the **union** of the held ones (cut to what the hub still offers) and the ticked ones; they shrink only with `newKey=1` (a key rotation after a leak, only this grant's scopes) or through unlink and connect again. A code that kept the key stores `made_key = false`, so a replay of it revokes nothing; a kept `signin` leaves the sign-in client alone, a kept entry in the ai app stays (its limits follow the ticks). The sign-in client secret is still renewed when sign-in is ticked, because the app receives it in the answer. The answer has `key` (and `ai.key`) **only when a key was made**; otherwise `keyKept: true` (and `ai: {base, keyKept: true}`), because only hashes are stored and an old key is never sent again. The consent page shows the scopes afterwards and whether the key stays or is renewed (text only). All older codes of that link, delivered ones too, are deleted. It is all-or-nothing: if a step fails, what was changed is put back (key hash, scopes, client, link row; entries created by the call are removed). Role assignments that the app no longer lists, and which the update dropped, do not come back. Logout tokens are queued only after success.
- **Expired codes** lose their encrypted keys at once: every page load and every exchange sweeps them; the empty rows stay 10 minutes so a replay is still recognised.
- `state` may be base64 or base64url (`A-Z a-z 0-9 . _ ~ + / = -`, 22 to 128 characters) and is URL-encoded in the callback; the verifier stays RFC 7636.
- Stored: `app_links` (one row per origin) and `app_link_codes` (hash, challenge, return address, the keys encrypted with the server secret until redeemed, then wiped; rows stay 10 minutes). Linking needs the server secret.
- The local-network tick uses `OidcRules.BackchannelProblem` (an issuer that is itself `http://localhost` is the development mode of that check, where the tick is never needed).
- Checked by running with a small fake asking app on 127.0.0.1 (page, sign-in, Verbinden, callback with `iss`, exchange, `DELETE`, reconnect note, 375 px dark). Not checked: a real app, an app behind a hairpin NAT, a phone. A review is still due.

**A4 (JulOS asks the `ai` app, 2026-12-01).** JulOS is also an *asking* app of the same protocol: the owner links JulOS to the `ai` app once (want `apps.manage`, the way back is `/settings/ai/link-return`, details in [AI-GATEWAY.md](archive/AI-GATEWAY.md)). With that link, ticking `ai` at JulOS's connect makes the app's entry in `ai`; the answer carries `ai: {base, key}` as an extra field (unknown fields are ignored by clients that do not use it), and the key at JulOS carries no `ai` scope. `app_links.ai_remote_id` (migration 037) remembers the entry in `ai`. Failures of `ai` roll the connect back.

#### 5.2 install link (owner, 2026-12-04: "through JulOS all of this is automatic")

The granting side of [SYSTEM-PLAN.md](archive/SYSTEM-PLAN.md) 5.2. An app that the Docker app installs is linked with no code typed anywhere and no browser step. Backend only; the owner's per-install consent page is a mockup first (nothing of it is built).

1. **The Docker app asks for a code.** `POST /api/apps/install-code` with its app key, which carries the scope `apps.install`. The owner gives that scope to the Docker app's key with `PUT /api/ai/apps/{id}` and the optional field `install` (true or false; left out it stays as it is; this call already needs the second factor like every change of a key). It is never ticked at connect, never given to an install grant, and no page lists it yet.
   Body: `{name?, origin, want: "signin,tools,notify,ai", signin_redirect, signin_post_logout?, signin_backchannel_logout?, signin_roles, private_network?, replace?}`. It is what the catalog entry asks for. JulOS checks it with the same rules as the connect page (one origin for every address, https, roles, back-channel policy).
2. **Scope cap.** The grant is `want` cut to what JulOS offers: `ai`, `signin`, `tools`, `notify` (`bindings` is not built; `apps.install` and `statements` can never be asked). A request JulOS cannot fulfil is refused at once and no code exists: `signin` without a set-up sign-in centre, `ai` without the linked AI app, `notify` without `signin`, a refused back-channel address. Budgets of the AI entry are the defaults.
3. **The code.** `jos_inst_` and 256 random bits, valid 30 minutes, single use, bound to the app's origin. Only its hash is stored (table `app_install_codes`); the code is in the answer once, `{code, expiresAt}`, and never in a log or in the audit. A new code for the same origin removes the unused older ones. An origin that already has a live link is refused (`409 already_linked`) unless the request says `replace: true` **and** the last install of that link came from the same issuing app (`app_links.installed_by`, migration 045; a link made on the owner's page, or by another key, needs the owner). `replace` is stored with the code and checked again at the exchange. JulOS's own origin and the AI app's origin are refused at issue and at exchange, and an install never holds `statements` or `apps.install`. `private_network` and a back-channel address cannot be set by the key holder (400); the owner sets them afterwards. The exchange only works while the issuing app is active and still holds `apps.install`; its unused codes are deleted when it is blocked, unlinked or loses the scope, and changing the scopes of a key always needs the fresh second factor.
4. **The Docker app writes the file** `install.json` into the new app's data folder (mode 0600): `{"hub": "<JulOS public origin>", "origin": "<the app's own public origin>", "code": "jos_inst_..."}`. The base reads it at first start, posts the exchange to `hub`, stores the key encrypted and deletes the file. The `origin` must equal the origin the code was issued for (checked at the exchange; a different one burns the code).
5. **The exchange** is the same door as the connect exchange: `POST /api/connect/token` with `{grant: "install", code, origin}`. No verifier: the code is a bearer secret, so it is single use, short, bound to the origin, and a wrong origin burns it like a wrong verifier burns a connect code. The answer is exactly the connect answer `{appId, scopes, key, base, signin: {issuer, clientId, clientSecret}, ai}`, with `issuer` the JulOS origin the app checks (RFC 9207), `signin` null when not asked. JulOS makes the entries (key, sign-in client with the roles, AI entry, tools owner = the owner) with the same code as connect and always a fresh key (`newKey`). Wrong tries are limited per address before anything is compared (the same limiter). A used code shown again with the right origin revokes what it made (as for a connect code), but only while the connection is still the one that code made: every connect, reconnect and reinstall of an origin is a new generation of its link (`app_links.generation`, kept in `app_install_codes.link_generation`), and after a newer generation an old code revokes nothing (plain `invalid_grant`); with a wrong origin it is a plain `invalid_grant` too. If a step fails, the connect rolls back as before, the code stays used and the Docker app asks for a new one.
6. **Audit:** `app.install.issue` (name, origin, scopes), `app.connect.done` and `app.connect.failed` as for connect, never a code or a key.
7. **The first person.** Nothing new is needed in the token: the sign-in centre already gives the **owner** the role `admin` in every app (`OidcAppStore.RoleOfAsync`), and the ID token and userinfo carry the person's one role in the claim `role` (one text, `admin` for the owner; `OidcTokens`), which is what the base reads. The base turns "no account yet, a person of the central sign-in arrives with `role` = `admin`" into its first administrator and refuses a central sign-in without it (AUTH-09, base 1.6.0). Other people come only with the role the owner assigned.
8. **Consent.** The owner's yes is two-fold: he freed `apps.install` on the Docker app's key (a second-factor action), and the Install click in the Docker app's page. A JulOS page that shows the grant ("what the app gets") before the code is made is a mockup first.

Size: M for JulOS. Built after the scopes and `X-AI-Person`, by the same builder. The base gets a dev pre-release tag to build its asking half against.

## Order of work

1. **(a) first**, the owner's steps and the real try with the calendar (M5). The JulOS chief fixes what the real try shows. The base builds H2 against the same hub in parallel.
2. **(b) stage 2:** merge the branch, test, release. **Merge prep waits until (a) is done** (owner, 2026-11-29); the branch stays as it is until then.
3. **(c)** review, `pages` side, real trial, release. Needs (a) not at all; start the review as soon as someone has time.
4. **(d)** only after the owner's go, and after (c), because it relies on roles and identities.
5. **(b) stage 3:** plan and review first; code only on the owner's go.
6. **(e)** after the key scopes (owner, 2026-11-30: next, same builder); it does not wait for (a).

The base works on H2 (its AI client) now and H5 (the notify outbox) later; JulOS provides the hub side of each, in the order above.

## What the owner does, in one list

- Switch AI on, sign in ChatGPT, run the self-test, issue the key, give the calendar address and key (the German guide in part a).
- Decide whether `notify` is wanted now (scopes and per-person counting were decided on 2026-11-30).
- Give the go for merging MCP stage 2, and try the first proposals on the phone.
- Register `pages` in the sign-in centre and take part in the real trial.
- Walk through the phone pass for 1.0 ([PHONE-PASS-1.0.md](archive/PHONE-PASS-1.0.md)).

## Requests from the apps (not yet in scope)

Collected so the owner can decide; nothing here is planned until he says so.

- **finance (2026-11-30)**, design in the finance repository, `docs/ARCHITECTURE.md` section 19:
  1. A start-page card that reads the capability `finance.balances` with the person's `sub` (balances and net worth, through the capability only, not through the hub status). JulOS has no capability or binding mechanism yet (contract stage 2+).
  2. Pairing keys and a choice of which apps are connected (relates to pairing 1b in [MCP.md](MCP.md) and the owner's decision of 2026-11-30: one key per app with scopes).
  3. `POST /api/apps/notify` for the app's notices (part d).
  4. Showing the app's hub status in JulOS (today JulOS reads the app's `/api/about` for the window; no status view).
  5. AI access through base's AI client (part a; usable once the owner switches AI on and issues a key).
- **todo (2026-11-30)**, for its milestones 2 and 3:
  1. A role `member` per family member in todo, arriving as `role` in the ID token: built (part c), waits for the sign-in centre's release.
  2. `POST /api/apps/notify` for chore reminders (part d); until then todo's reminders come only from the calendar block.
