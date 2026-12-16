# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`. The old JulOS line ended at 0.37.0; its changelog is in git history (before the root move, decision 105).

## Unreleased

- Diagnose, on a long-running install: the head counts an app that does not answer and a link that was cut with nothing in its place; a link replaced by a newer one of the same app is shown as "Replaced" and not counted. Such rows get "Remove" (with a question; a live key is taken back first). Dates read the short way ("14.12., 20:12"). The backup card says when the recovery key is not confirmed yet, with the way to set it up. Without the key of Caddy's setup door (an install older than the start package) the domain card says that Caddy keeps the domain and the certificates and opens Caddy.
- An install that had people before the guided setup came is never put into it: no banner "Setup: step n of 7" and no first visit to the steps (decision 136).
- Diagnose (settings, "Diagnose · nur für dich", the owner alone): the state of the install at a glance: a head that counts what needs you, Caddy's setup state per name (DNS, certificate, route), the links of the apps with "Connect again", the backup with "Back up now", the versions against the store catalog and the error reports of the apps grouped as new, rare and fixed, each with its detail and a button to clear it.
- Guided setup after the first account: JulOS leads its owner through four more steps on the base's setup frame: your address (only at home with the certificate guide for iPhone, Android, Windows and Mac, or your own domain with a live status), apps to install from the store, the backup (a second folder and the recovery key; optional) and inviting a first person (a link with a QR code; optional). The steps are the owner's alone.
- First start: a fresh JulOS asks for the setup code, then language and time zone, then the first account with a passkey or a password; a second factor is offered and stays optional. All seven steps share one counter "Schritt n von 7" and lead on with one tap; the last page lists what is done and what was skipped, with one button each.
- Quiet hours (settings, "Mitteilungen"): each person sets a window and its weekdays; inside it notices still land in the bell but their push waits, and one summary push comes at the end. Approvals of the AI, security and sign-in notices always come at once.
- Backup: a new daily dump is encrypted (the file name ends in `.sql.gz.enc`; it needs the server's secret key, or the recovery key, to open, as the restore command already asks); older `.sql.gz` dumps still restore and leave with the retention. The settings, the page, the recovery key and its file are as they were (decision 134, `docs/BACKUP.md`).
- Error reports from apps: an app can send JulOS its own error reports (what failed and where, no data of people) through a new door with its own plain right "report", which every new link carries; an older link without it stays valid. JulOS groups the reports per app, keeps at most 500 groups per app and deletes a group that was not seen for 30 days. Only the owner can read and clear them, on the diagnose page (decision 133).
- Sign-in service (step 2a, not deployed): the new command `signin-copy` copies the people, passkeys, apps and signing keys of JulOS (not the sessions: everyone signs in once after the cutover) into the sign-in service's database and checks every table by count and hash (and the way back with `--reverse`); the service has its own cookie names and lets only the owner give the administrator role. JulOS itself is unchanged.
- Foreign apps: the Docker app can ask JulOS for a standard sign-in client for an app of another platform that it installs from its catalog, so signing in works at the app's first start with no second step (a new part of its own door, decision 129). The secret is given once; a repeat call changes nothing and gives none. JulOS reads the app's own roles from its address every 10 minutes and adds the ones that are new at the end (it never removes or reorders), and the app can send messages to its people (`admins`, `everyone` or one person) with its own token. The store marks such a tile "Foreign app" and says on its install page that the app is not from the app family and gets access to Docker. The Install tap of such an app makes no install code and shows no rights of the family.
- Sign-in centre: apps of other platforms can sign in with a standard OIDC client library (authorization code with PKCE, signed ID and access tokens checked through the key set, roles as claims with the scope `roles`, refresh tokens, back-channel logout, RS256 or ES256 per client). Today's apps are read as before (decision 124, `docs/OIDC-CLIENTS.md`).
- Apps that are too old are not linked any more: JulOS asks the app for its base version first and says "This app is too old for JulOS. Update it first (it needs base 2.0.1-dev.38 or newer)." instead of a link that half works. A new app that is not running yet is linked as before.
- Start package (draft): `deploy/start/get.sh` brings up JulOS, the Docker app, Caddy and one PostgreSQL on a fresh server with Docker, linked to each other, and prints the address and the setup code. The new command `install-code` makes the install code of an app before it starts.
- Start package: Caddy is pinned to 1.0.0-dev.11 and gets a one-time key for its setup door; JulOS keeps that key sealed (new command `setup-key`) and can hand Caddy the first domain and names (`StartDomainSetup`, `ReadDomainSetup`, command `setup-domain`; no page yet). A nightly workflow (`e2e-nightly`) brings the whole package up on a clean machine and checks every step.
- Approvals: a dangerous terminal request of the Docker app (`open_terminal`) from a chat has two choices, "Only this time" and "For this session". The second lets later terminals of that app in that chat run without asking, until the chat ends and 24 hours at most; each is signed for its own arguments. Every other dangerous tool asks every time. The list of permissions for chats names the tool.
- Only the owner of JulOS can let an app use machines, agents, the vault, the AI app's host role or the AI app's entry; another administrator can still connect an app and give it every other right.
- The machines and agent doors of JulOS answer only for people who have a role in the app that asks; for anybody else the answer is "not found".
- The docker app gets an install code only for the address its app really runs at (`not_stack_address` otherwise); nothing is made for another address or when no address is known.
- Base 2.0.1-dev.38: an app linked to JulOS already takes a new link code from JulOS (a Connect at its new address), keeping its people and roles; base 2.0.1-dev.37: the activity ring and the base's widening of a link.
- Base 2.0.1-dev.37: a right the app declares is added to its live link by the base itself (decision 776); JulOS no longer writes the base's table. The Grant tap uses it.
- The docker app's door answers "is it linked" only for links its own codes made, at most 120 times an hour, and the code limit holds for calls in parallel.
- Store: Grant works only on a link the store made at the address the app runs at.
- Store: a linked app whose strong rights (agents, machines, vault) its link does not hold yet shows "Not given yet" and one tap **Grant** on its tile; the AI app's own role is granted the same way.
- The docker app's tools can ask JulOS for an install code of an app and see whether an address is linked (a new door with its own right "install", only for the docker app's address). The code carries the plain rights; strong ones wait for your tap on the tile.
- Store: Connect also links an app that was linked by hand before, at the address it runs at, with the same one tap; the old link is replaced.
- Store: Connect never reuses the address of a job that failed (it asked for "pages-2" again); it takes only an address that worked, else the app's plain name.
- The store tiles show each app's own icon, or the first letter of its name, instead of one grid symbol for all.
- Store: an uninstall that leaves data behind counts as done, ends the app's link to JulOS and tells you what stayed ("The app is removed; this data stayed: ...").
- Store: Connect asks the running app how it wants to be linked (its roles and the rights it declares, from its own about) instead of guessing; what the app says never adds a strong right the tile did not show.
- Store: Connect never makes up an address like "ai-2": without a known address it asks for the app's plain name under your domain, and tells you in words when that name is used by something else ("host_taken"). An app that is linked at an old address while it now runs at another shows Connect again, and the new link replaces the old one (the AI app's address follows).
- Base 2.0.1-dev.35: a newly installed app appears by itself at the end of your desktop and phone home screen, also when you arranged them before; an icon you remove stays removed.
- Store: an app that runs but is not linked to JulOS gets **Connect** on its tile: one tap links it where it is (its data and version stay, it restarts once). An app that is not installed, a system app too, gets **Install**; what the docker app found of an app that does not run shows "Found, not running" and Install. Install and Connect start at once and ask nothing (decision 118); only reinstall and uninstall still ask.
- Store: the tile says what the app will get from JulOS (the strong rights marked), and the page of the job lists the rights its code carried.
- Store: an app is shown as linked whoever linked it, and **Open** works for an app that was not installed from the store.
- Base 2.0.1-dev.33: a dangerous step (a new app, a role, a key, a reinstall, the backup key) asks "Really?" on the same page instead of signing you in again; nothing happens until you press the button. An app that asks for a fresh sign-in no longer sends you through one: it gets the sign-in time and decides itself (decision 117).
- Store: the apps are tiles (symbol, name, one sentence, state and one button: Open, Install or Progress); the name leads to the app's page, the latest installs are folded under "History".
- Store: the page of an install shows its progress by itself (the step in words, "n of m" with a bar, the way on when done, the reason and "try again" when it failed); the "Refresh" button is gone.
- Base 2.0.1-dev.25: an app in a window of the desk signs in silently, or with one tap in a small window, and a person who signed out of an app is not signed back in by itself; JulOS's sign-in keeps that window connected to the app (decision 115).
- Base 2.0.1-dev.22: a session is renewed only on a top-level page load, so nobody is signed out by a lost renewal; the tool doors of the apps accept JulOS's statement alone (the AI one-click); the page's actions stand in the top bar.
- A silent sign-in (prompt=none) from an app on another site is bounced once through JulOS's own page, so a signed-in person is recognised (decision 114).
- The AI app installs with one click from the store: JulOS makes it its AI app by itself, the AI app hands JulOS its key, and it finds every linked app's tools without a connect of its own (decision 113).
- Base 2.0.1-dev.13: a new version of JulOS arrives by itself at the next page load; the note "A new version is ready" is gone.
- A signed-in person without a role in an app can ask for access: the page "No access" has a button "Zugang anfragen" (an app in the mode approval or open), shows "Anfrage wartet" while the owner has not answered, and a turned-away person may ask again after 24 hours.
- The AI app reaches an app's tools only through the app's live link (decision 106): the table `tool_apps` and the owner's page `/centre/tools/apps/<id>` are gone; an app without a link shows "Not linked" in `/centre/tools`.
- The size limit of an agent's answer (600,000) now counts bytes, not characters, and `docs/AGENT-DOOR.md` names the real limits (answer, and the whole message on the link).
- The installer shows a wrong or expired pairing code in English, like every other answer of the agent's doors, instead of a mix of German and English.
- Rename, pair and delete opened from a machine's page now return to that machine (cancel, close and save), not to the list.
- A hand-made post to a machine's page with an unknown step now says it was not known instead of "Saved".
- The page of a machine says "answered by the older single agent" only where that is true; a new agent that merely names the word is shown as "Not set up" for the other role.
- An agent that is removed, or whose machine is deleted, while it connects no longer stays connected: the link checks its token again once it is registered.
- Pairing an agent again now closes the open link of the old agent of that role (the other agent of the machine stays connected).
- The consent for the rights `hosts` and `agent` now says what they give: the machines of every person of this JulOS, not only of the person who agrees (HAD-01).
- Sign-in centre: one dead app no longer holds up the sign-out messages of the other apps.
- Giving a person a role on the role page ends their waiting request for that app.
- An invitation whose role the app dropped meanwhile is refused with a clear text ("out of date") instead of making a person without a role.
- After a sign-out the browser is no longer sent to the post-logout address of a blocked app.
- AI approvals: a dangerous request is allowed with the button alone, no passkey or code (base decision 575); it is still never allowed for a chat, and the statement carries no `stp`.
- AI approvals: you can stop (block) and delete an access on "Accesses"; an old unused access no longer fills your limit of 50.
- AI approvals: the sheet shows what the AI sent without zero-width or direction marks and without padding, cuts long texts with "... +N" and offers "Show everything"; the list shows the tool name beside the title; the sheet says whether the agent may have read outside text, whether it is still waiting and how it ended.
- AI approvals: an allowed request that was not used yet can still be denied.
- AI approvals: asking again with the same values as dangerous makes the waiting request dangerous (an allowed routine one is cancelled and asked again); asking from another chat moves the request to that chat.
- Unlinking an app now ends every access level, open request and permission for a chat in it; a level can always be lowered; the badge "Link of the app ended" has its text.
- The AI app is never a target of its own tool calls; a chat id is 1 to 64 characters everywhere, also for the end of a chat; the proposal door no longer answers `notified`.
- Store: an uninstall that the docker app refuses no longer removes the app's entry at the AI app, and an uninstall takes back only the link of the app itself, not of another app at the same address.
- Store: an install, reinstall or uninstall that the docker app keeps answering without an end now times out after three hours, so the app is no longer "busy" for good.
- Store: an app keeps its "Linked" mark in the list after a reinstall.
- The name of an app at the AI app stays within 60 characters when a key is renewed or a name is numbered.
- Renewing the key of an app with the AI right no longer removes the old AI entry before the change is saved; when saving fails, the old entry stays and the new one is removed again.
- The install code form now offers all seven rights (vault, machines and agent were missing).
- A message of an app with a dedupe key is dropped as a duplicate for the same person whatever way the app writes the person's id.
- A message of an app to a role no longer names a person who has not signed in yet by an internal id (the answer leaves the person out).
- Install codes that ran out no longer count against the limit of open codes.
- Backup: "I have saved it" confirms the recovery key that was shown, not a newer one made in another tab; the page names the date of the waiting key.
- Backup: changing or clearing the second place takes the plain copy of the key from the place that was left, or says that it could not be reached.
- Backup: the root folder written as `/.` is refused as a second place.
- Backup: "Back up now" is finished and recorded even when the browser goes away.
- Backup: the page no longer reads every dump on a visit; the checksum column says what is noted and `ok` only for what the restore test read.
- Backup: trouble with the key files after a good dump keeps the dump and the retention and no longer makes a new dump every hour.
- Backup: `backup restore` ends with exit code 4 when the database is restored but the key could not be put in place; code 3 means only that the key does not fit and nothing changed.
- Import: a count that does not add up takes the whole import of the accounts back, so "nothing was written" is true.

## Machines (step 6a+6b)

- Store: an install over a link the store did not make asks for a tick ("Replace the existing link") and then takes the old link back itself; the text of the docker app's code `protected` now says what it means.

- The list of machines, the agent at its old paths, the hosts door `GET /api/hosts/v1`; the vault header is now `X-JulOS-Person`.

## 1.0.0 (2026-12-13)

- The new JulOS is the repository root; the old JulOS is removed from the tree (it stays in git history).
- The progress page of an uninstall now says the app is removed, not that it is running with its address.
- Host agent 0.14.1: `POST /v1/host/wol` sends a Wake-on-LAN packet to a target named in the root-owned permission file (word `wol`, lines `wol NAME MAC [BROADCAST]`).
- Base 2.0.0 (the release): the stacked-area chart legend fix, card titles and `?nodesk=1`. The walkthrough still reports the phone pill without places; the fix comes with base 2.0.1.
- The backup moves into the data volume, `data/backup` (decision 104, replaces 79): no third volume (OPS-01), the server makes the folder, and `/settings/backup` says it lies on the same disk as the data; a second target on another disk is the copy off the disk.
- Base 2.0.0-dev.73: the PC desk shows the apps as icons on the wallpaper and a new desk pins the first four in the taskbar (user test #32). The apps of the desk: invite a person comes last, so a new taskbar pins AI approvals, machines, store and the centre.
- Base 2.0.0-dev.72: the taskbar replaces the dock, windows of an app group under its icon.
- On a PC every place of JulOS (machines, AI approvals, store, centre, settings, account) opens as a window of the desk; the address bar still takes you to the place, as a window on the desk. The phone keeps the pages.
- "My apps" is gone: the apps are on the desk and in the start panel. "Invite a person" is an entry of the start panel.
- The owner gets a notice (bell, toast, push) when somebody asks to join an app, linking to the request.
- Settings are the base's one page inside the menu: Personal (appearance, account, AI), then Administration (the backup for the owner, installation, connections); no second "Einstellungen" (UI-12).
- Machines: a row opens the machine; pair, rename and delete are in the row menu and, on the machine's page, in the head; rename and pair open as dialogs; delete asks "Delete {name}?" (#20).
- The centre: the page of an app has its steps in the head, and its small forms open as dialogs.
- Base 2.0.0-dev.70: a phone signs out in the ⋮ menu, the pill has four places and "More", error pages speak the person's language, solid toasts. The first four places of JulOS (the pill) are Start, AI approvals, Machines, Store; Apps and the centre follow under "More".
- Adding a machine is one step: after "Hinzufügen" the same dialog shows the codes and the command at once (user test #19); `/hosts/<id>/pair` stays for machines added earlier.
- The store settings are a dialog over the store page, no page of their own (#22).
- A too long machine name reads "Höchstens 60 Zeichen." (#28).
- Base 2.0.0-dev.69: calm phone bar (page title, four places and "More", decision 470), bar charts, FileDrop capture, six new icons, desk dock pills (475), the walkthrough takes a devq slot (476).
- User test round 1, JulOS faults: "Rechner" is a place in the side menu, phone bar, start menu and desk (#3); the approval button "Ablehnen und Zugang stoppen" fits a phone and the code blocks wrap (#7); the machine list has one column for agent state and version and fits at 1440 px (#8); the store shows one "Einstellungen" button (#9); the machine name field names its limit of 60 characters and no longer cuts a pasted name silently (#13).
- Version 1.0.0-dev.1 (decision 95).
- The store marks JulOS, docker-app, Caddy and ai as system apps ("System") and offers them no Uninstall and no Reinstall; JulOS refuses both itself (`store.system_app`), as does docker-app (decision 94).
- Two agents per machine (decision 93, agent 0.14.0): a machine with a desktop has the sandboxed system service (role host) and the session agent (role desktop); JulOS sends `/v1/host/*` to the first and everything else to the second, the session agent never answers a host request and never reaches the root helper, an old single agent keeps working. The installer sets up both, the host page shows two lines (System, Desktop), migration 011.
- The page "signed out" (`/oidc/signed-out`) no longer answers 500 when a stored signing key cannot be read: it reads the keys only for a request that brings an `id_token_hint`, and a failure there is just no hint. Also: the pages `/oidc/problem`, `/oidc/no-access`, `/oidc/signed-out` and `/oidc/end-session/confirm` are door cards with their heading in the page itself (also without script), the "Cancel" button of the sign-out question has its icon, and the values of an AI request on the approval page scroll sideways instead of widening the page on a phone.
- The store takes one press: Install, Reinstall, Uninstall and saving the store settings are confirmed by their own button, no "Confirm it is you" page (decision 91, base decision 465); base 2.0.0-dev.65.
- An app in a desk window can sign in at JulOS (decision 90, completes 89): the desk page frames its own origin (`frame-src 'self'`) besides the app origins; base 2.0.0-dev.64.

- The settings of the old JulOS on the import (step 9b, decisions 82 to 87, docs/IMPORT-SETTINGS.md): one table says what becomes of each old key; language, light or dark, colour, the side of the dock and the trusted proxies are carried through the new rules (a value a rule refuses is listed, not written), everything that belongs to features gone with the new cut or to the old secret key is left out with its reason, unknown keys are listed, and the uploaded wallpapers are counted and reported as not carried (a gap of the base).

- The backup (step 9a, decisions 70 to 81, docs/BACKUP.md): a daily dump of the whole database to the folder `data/backup` (gzip, one snapshot, a `.sha256` beside it, retention in days, the newest never removed), a folder as second target (copied, read back and compared), a weekly restore test in a throw-away schema, the recovery key (shown once, only the wrapped key is kept, `secret.key.wrapped` beside every dump), the page `/settings/backup` for the owner of the centre, and the container command `dotnet JulOS.dll backup create | restore FILE` whose restore changes nothing until every sealed value opens with the key that is to apply. Five settings (`backup.enabled`, `backup.time`, `backup.keepDays`, `backup.copyPath`, `backup.keyCopy`); migration 010. No backup volume (OPS-01): the folder lies in the data volume and the server makes it.

- Widgets of linked apps (step 5c, decision 68): a worker reads the `/api/about` of the apps a window may frame every 5 minutes (bounded, guarded, no redirect) and the desk offers their widgets, framed at the app's own address, to the people who have a tile for the app.

- Messages from apps (step 5b, decisions 65 to 67): `POST /api/apps/notify`, the door the outbox of every connected app calls, behind the connect right `notify`; it reaches only people with a role in that app and tells them through the base's notifications (the bell and the phone's push). A request for an AI approval is told to the person too (`/approvals/<id>`).

- The desktop (step 5, decisions 60 to 64): `/` is the base's desktop with the person's apps, JulOS's own places, the windows of this device, the widget picker and the search of every source; without script the grid is links and every change is a form. What the start page showed is now `/apps` ("My apps"). `DeskMemory` keeps the origins a window may frame and the apps in memory, read again every 20 seconds and after a link changes.

- The agent door for apps (step 6c, decisions 57 to 59): `POST /api/agent/v1/hosts/{hostId}/request` behind the new right `agent` forwards an app's request to the agent of the person's machine without understanding it (docs/AGENT-DOOR.md).

- App links and install codes (step 4, decisions 32 to 36). An app connects itself at `/connect` with the rights `tools`, `signin`, `notify` and `ai`; the answer of the exchange carries the sign-in client (`signin`: issuer, client id and secret) and, for `ai`, the key of its entry at the AI app; all of it is made inside the base's exchange, so a failure leaves nothing behind. Unlinking (or taking a right away) blocks the sign-in client and ends its sessions with a logout token, ends the yes for its chats and removes the entry at the AI app (a removal the AI app does not answer is retried every hour). `/centre/apps/<id>` shows where an app is linked from. Migration `006_app_links.sql`.
- Install codes: the owner makes a code for an app's origin at `/centre/install` (with a proof): once, 30 minutes, one origin, shown once. A replay takes back only the link its own exchange made; a live link is replaced only by the store that installed it; JulOS's own address and the AI app's are refused.
- **Change:** the tools of a linked app take their address and their `app` id from the link; `/centre/tools/apps/<id>` is read only for a linked app and stays only for an app nobody linked (decision 32 supersedes 24; decision 106 removes the page).
- The command `import-accounts`: carries the accounts of a restored old JulOS (people with their ids, password hashes, authenticator secrets re-sealed, recovery codes, passkeys, the sub the apps know them by, the security history, owner as administrator) into an empty new database in one transaction. Migration `001_person_sub.sql`.
- The sign-in centre (OIDC issuer) of the old JulOS, on the same addresses: discovery, `/oidc/authorize`, `/oidc/token`, `/oidc/jwks`, `/oidc/userinfo`, `/oidc/end-session` and the back-channel logout; code flow with PKCE S256, ES256 ID tokens with the role of the person in the app, the sign-in and the confirmation as pages of the base. Migration `002_issuer.sql`. `import-accounts` now also carries the apps (client id and secret as they are), the roles per app, the signing keys (re-sealed with the new key) and the address of the centre.

- The administration of the sign-in centre, for its owner: `/centre` (the apps with state, roles and sessions, the address, the owner, the signing keys), register an app (the secret is shown once), change, block and unblock, a new secret, remove, the role of each person per app (give, change, take away), the address of the centre, hand over to another administrator and rotate the signing key; every step asks for a proof and writes a history line. **Behaviour change against 3b:** only the pinned owner (the setting `oidc.owner`, carried by `import-accounts`) is `admin` in every app; another administrator of JulOS has the role of `oidc_roles` like anybody else.
- `SignToolStatement` signs the statement of the hub for one tool call of the `ai` app (`tool+jwt`, 30 seconds), as the old centre did and as the tool door of the base accepts it.
- The door of the AI app's tool calls, on the same addresses as before (`POST /api/tools/v1/statement`, `/proposals`, `GET /proposals/{id}` with a long poll, `/gone`, `/values`, `/end`), behind the connect key of the AI app (scope `tools`, address in the setting `tools.ai_origin`). Migration `003_tools.sql`: clients, their level per app, the requests (values sealed, wiped when they end), the "yes for this chat" and the history of the door.
- `POST /api/tools/v1/chats/end` (the AI app says a chat ended): the grants of that client for that chat end at once (`ended_by` chat_end, migration `005_chat_end.sql`), 204 also when there was none.
- The new approval **"Für diesen Chat"**: for a normal (not dangerous) request that comes from a chat, the person can allow all normal tools of that one app for that one chat, until the chat ends and 24 hours at most; the statements are then signed in the mode `chat`. Dangerous tools always ask (with a fresh passkey or code) and have no such button.
- Pages for every signed-in person: `/approvals` (waiting and finished requests), `/approvals/<id>` (the values as they will be sent and the buttons), `/approvals/chats` (the permissions for chats, end one or all), `/approvals/clients` (what each AI access may do in each app; more rights ask for a proof). For the owner of the centre: `/centre/tools` (the AI app and how each app is reached).
- The statement of mode `chat` carries `chat`, `app` and `cex` (at most 24 hours after `iat`); the signer refuses anything the base's reader would.

- How people come into an app (steps 3d and 3e, decisions 28 to 30): a mode per app (invite, members, approval, open; default invite) and a default role, set by the owner on the page of the app; the invitation of a person to one or more apps with a role in each (`/invite`: the owner with any role and a proof, a member with the default role of an app that lets members invite); registration at `/register?for=<client id>` with the roles written by the base's hook in the same transaction, a request that waits for the owner in mode approval (answered on the app page). A person sees on the start page only the apps they have a role in. Migration `004_access.sql`.
- The menu shows "Sign-in centre" to its owner alone (`Place.Check`); the centre's raw doors are in the base's one list (`BaseAppOptions.RawDoors`); `Components/Facts.cs` is gone (the base's `Facts`).
- The store (step 4, S4, decisions 37 to 40): `/store` for the owner lists the apps of docker-app, proposes the address and the reach, and installs with ONE click (a proof); JulOS makes the install code for that origin and follows the job (`/store/installs/<id>`: steps, a question of docker-app with a link, the outcome); uninstall (the link is revoked, docker-app is told) and reinstall; `/store/settings` for `store.dockerapp_origin` and `store.hub_inner`. Migration `007_store.sql`.
- The import carries the live app links of the old JulOS as connected apps with their generation, sign-in client and entry at the AI app, WITHOUT their keys (the old form is not the base's: each app reconnects once); `ReadAppOrigins` lists the app origins for the desktop of step 5.
- The import waits a moment and looks again before it says the staging copy is in use.
- Security review of steps 3a to 3e: `docs/SECURITY-REVIEW-3.md`.

## 0.1.0

- Made from base 2.0.0-dev.8 with `new-app.sh`.
- Start page only; the example feature of the start app is removed. The move is planned in `docs/ON-BASE.md` of the repository root.
