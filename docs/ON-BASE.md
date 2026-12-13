# JulOS on the base: the map (step 0 of the move)

Status: **a plan; step 3a (the accounts import) is built (now at the repository root), see its row below.** Written 2026-12-07 from `dev` (after 0.37.0 and the restore key fix). The owner decided on
2026-12-07 that the JulOS core moves onto the shared base **all at once**: the new JulOS is built completely on base 2.0 beside the
old one, then switched over in one step. The visual plan with the 13 steps, the risks and the mockups is the artifact
"JulOS-Umzug auf Base" (linked in the project, not in this public repository).

This page says, for every part of today's JulOS, where it goes. A builder of steps 2 to 9 reads the row of their part and does not
invent a place. When a row is wrong, change it here first, then build.

## The owner's answers (2026-12-07)

1. The new JulOS lives **in this repository**, in a new project folder on `dev` with its own image. The old projects stay beside it
   until the switch and are deleted afterwards.
2. The base gets **one exception to PAGE-01**, the "workspace" (Arbeitsfläche), for exactly four things that are script by nature:
   the desktop, the remote picture, the terminal and the file explorer. Everything else is an ordinary server page of the base.
3. **Passkeys move into the base for every app** (this reverses "no passkeys in base" of 2026-12-04; Fido2 enters CODE-02 through
   the base). SSH.NET stays a package of JulOS only, written down in `docs/DECISIONS.md` with its reason (the terminal and SFTP).
4. The old **Caddy, DDNS and Services modules are not moved**: the `caddy` app takes routes and DNS, the apps' live widgets take the
   service tiles.
5. **Start now:** step 0 (this page) and step 1 (the base: the PAGE-01 exception, passkeys, the eight desktop parts) at once.
6. **OPS-01/OPS-02:** a written exception for JulOS (session user, agent socket, host upload and backup folders) rather than moving all of it behind the agent now.

Assumed without a question (say so if wrong): everyone signs in once after the switch (sessions are not carried); the host agent and
its protocol stay as they are; `cleaner` comes later as a machine function, not in this move.

## Size of what moves (counted 2026-12-07)

| What | Count |
|---|---|
| C# in `src/` | 336 files, about 53 600 lines |
| JavaScript in `wwwroot` | 138 files, about 33 800 lines |
| HTTP endpoints (`Map*`) | about 200 in 34 files, plus 3 WebSockets |
| Tables | 47 (3 of them already dropped by `040_ai_leaves_julos.sql`) |
| Migrations | 45 |
| Environment variables read | 65 |
| Background workers | 7 |
| Packages beyond the base's CODE-02 | SSH.NET, Fido2 (+ Models, Cbor); NSec/libsodium and the OpenIdConnect package are referenced but used by no source file (drop) |

## The new project

The new app lived in the self-contained folder `next/` until the root move (decision 105), because the root `Directory.Packages.props` and `Directory.Build.props` of the old projects would otherwise apply to it. Since the move `next/` is the repository root; the old projects are in git history (the last old release is 0.37.0) and old-only docs are in `docs/archive/`.

```
src/JulOS/            the app on base 2.0 (the four calls of BaseApp, layout of decision 330 D)
  JulOSHost.cs             BaseAppOptions (id julos, name, icon, roles, accent) and the four calls
  Data/<Topic>/            records that check themselves
  Logic/<Topic>/           rules of more than one statement (take a transaction)
  Service/<Topic>/         one class per operation, with area, operation, permission, danger, [Tool] or [NoTool]
  Pages/<Topic>/           server pages; the four workspaces as pages whose body is a script workspace (PAGE-01 exception)
  Components/              stopgaps only, each marked for the base (CODE-07)
  Integrations/            everything that talks to another system: RDP, VNC, SSH, SFTP, agents, push service, other apps
  Workers/                 everything without a request
  Migrations/              the app's own set, starting at 001 (fresh database, filled by the import)
  Texts/, Assets/          de/en texts; app.css with the accent only
The one-way import from an old JulOS backup into the new database is a command of the app (`dotnet JulOS.dll import-accounts`, decision 7 of docs/DECISIONS.md): `Integrations/Import`, `Logic/Import`, `Service/Import` (step 3a built; later slices add their tables to it)
```

Topics: `Hub` (sign-in centre, apps, links), `Desktop`, `Hosts`, `Agents`, `Remote`, `Files`, `Notices`, `Settings`, `Backup`, `Tools`.

## Endpoints: old file to new place

| Old (`src/JulOS.Frontend/…`) | Endpoints | New place | Note |
|---|---|---|---|
| `Auth/AuthEndpoints.cs` | 12 | the base's door pages (`/sign-in`, `/setup`, `/sign-out`, `/account`) | the base's own; JulOS keeps nothing of it |
| `Auth/PasskeyEndpoints.cs` | 9 | the base (passkeys, step 1) | step-up already in the base (AUTH-15) |
| `Security/SecurityEndpoints.cs` | 14 | the base's `/account`, `/people`, history; JulOS `Service/Settings` for the backup key and confirm mode | confirm mode maps to the base's step-up window |
| `Oidc/OidcEndpoints.cs` | 8 | `Service/Hub` + raw doors (`/.well-known/…`, `/oidc/…`) | same issuer address, same keys, same `sub` values (step 3) |
| `Oidc/OidcAdminEndpoints.cs` | 13 | `Pages/Hub` (apps, roles per app) | per-app access of the vision (base 2.0) |
| `Link/AppLinkEndpoints.cs`, `AppKeyEndpoints.cs`, `AppInstallEndpoints.cs` | 9 | the base's connect (CONTRACT-03) + `Service/Hub` | carry the fixes of the thread "App-Verbindungen in JulOS absichern" (PORT-LIST) |
| `Link/AiLinkEndpoints.cs` | 4 | `Service/Hub` (the link to the `ai` app) | |
| `Mcp/McpEndpoints.cs`, `McpApprovalEndpoints.cs`, `McpStatementDoor.cs` | 22 | `Service/Hub` (signed statements, approvals on the phone) | the base's tool door covers JulOS's own tools; the statement signing stays JulOS's |
| `Notify/NotifyEndpoints.cs` | 3 | `Service/Notices` (raw door for apps) | |
| `Push/PushEndpoints.cs` | 10 | `Service/Notices`, `Integrations/Push` | VAPID keys carried, so devices keep receiving |
| `Hosts/*` (4 files) | 21 | `Service/Hosts`, `Pages/Hosts` | host actions keep their confirmation (danger `dangerous`/`critical`) |
| `Agent/AgentEndpoints.cs`, `AgentLinkEndpoints.cs` | 16 + 1 WebSocket | `Service/Agents`, `Integrations/Agents` (raw door) | protocol unchanged ([AGENT_API.md](AGENT_API.md)); agent tokens carried |
| `Connections/ConnectionEndpoints.cs`, `Folders/FolderEndpoints.cs` | 15 | `Service/Remote`, `Pages/Remote` | |
| `Remote/RemoteEndpoints.cs` | 5 + 2 WebSockets | `Service/Remote` (ticket), `Integrations/Remote` (streams) | the streams are raw doors with the session; measured old against new |
| `Files/FileEndpoints.cs`, `RemoteFileEndpoints.cs` | 20 | `Service/Files`, workspace page `Pages/Files` | root through the agent keeps every-action confirmation |
| `Workspaces/WorkspaceEndpoints.cs` | 4 | `Service/Desktop` | |
| `Settings/SettingsEndpoints.cs`, `WallpaperEndpoints.cs` | 6 | the base's settings (OPS-03) + `Service/Settings` for the wallpaper | |
| `SystemInfo/SystemEndpoints.cs`, `About/AboutEndpoints.cs`, health in `Program.cs` | 3 | the base's `/api/health` and `/api/about`; "About JulOS" becomes a page | |
| `Tools/NetToolEndpoints.cs` | 4 | `Service/Tools` | ping, DNS, ports |
| `Modules/ModuleEndpoints.cs`, `ServiceEndpoints.cs` | 18 | **dropped** (answer 4) | |

## Tables: old to new (the import, step 3 onward)

| Old tables | New | Import |
|---|---|---|
| `users`, `recovery_codes` | the base's accounts | same ids; the Argon2id hash format matches (64 MiB, 3 passes); TOTP secrets read with the old key and written with the new one |
| `sessions` | the base's sessions | not carried: one new sign-in |
| `passkeys`, `passkey_challenges` | the base's passkeys (base 2.0.0-dev.6, AUTH-17, decision 388, `018_passkeys.sql`) | passkeys carried (credential id, public key, sign count, name, created, last used; the user handle is the bytes of the user id, as in JulOS, so ids must stay the same); challenges not. The base's setting `site.address` must be JulOS's address of today, or no passkey works |
| `security_audit` | the base's history (by person id, decision 382) | carried |
| `oidc_keys`, `oidc_apps`, `oidc_roles`, `oidc_grants` | `Hub` | carried as they are: the apps must not notice |
| `oidc_codes`, `oidc_tokens`, `oidc_logouts` | `Hub` | short-lived: not carried |
| `app_links`, `app_link_codes`, `app_install_codes`, `app_notify_choice` | the base's connect + `Hub` | carried (open codes not) |
| `mcp_clients`, `mcp_client_apps`, `mcp_client_hosts`, `mcp_audit`, `tool_proposals` | `Hub` | clients and history carried; open proposals not |
| `connections`, `folders`, `workspaces` | `Remote`, `Desktop` | carried; connection secrets read with the old key, written with the new one |
| `hosts`, `agents`, `agent_codes`, `host_audit` | `Hosts`, `Agents` | carried (agents keep their tokens); open codes not |
| `files_audit` | `Files` | carried |
| `push_subscriptions`, `push_vapid`, `alert_settings`, `alert_state`, `alert_log` | `Notices` | carried |
| `user_settings`, `instance_settings`, `user_wallpaper` | the base's settings + `Settings` | carried key by key through a table of names; unknown keys are listed, not guessed |
| `services`, `ddns_history` | — | dropped (answer 4) |
| `ai_apps` | `Hub` (the keys of the connected apps, scopes `signin`, `notify`, `bindings`, `tools`; old name kept from before 040) | carried: without it no connected app can call JulOS |
| `ai_providers`, `ai_usage`, `ai_usage_person` | — | already dropped by 040 |

The import reads a **backup** of the old JulOS, never its live database, so it also proves the backup comes back. It writes the new
database in one transaction and prints counts per table, old and new.

## Step 3: accounts and the sign-in centre (plan)

The owner's answers of 2026-12-07: the sign-in centre (the OIDC issuer the apps sign in through) **stays JulOS's own** in the new app,
it does not go into the base (a server part goes there only when a second app needs it, CODE-07). At the import the pinned owner
(instance setting `oidc.owner`) becomes `admin` and **every other person `member`**. Step 3 builds **both**: the move of today's
sign-in, and the new access per app (invite per app, self-registration per app, off by default).

Everything here touches sign-in and keys: Sonnet builds with high effort, Opus reviews every slice, and slice 3e ends with a
security review before anything is merged.

| Slice | What | Done when |
|---|---|---|
| 3a | **The import, accounts part** (the command `import-accounts` of the app, not a separate tool, decision 7; **built 2026-12-07, awaiting review**: tests green against PostgreSQL 16, the walkthrough and the sign-in with a real passkey were not run): reads a backup of the old JulOS, writes users with the same `id` **and the same `oidc_sub`** (the id the apps know), password hashes as they are, TOTP secrets read with the old key and written with the new one (recovery codes are SHA-256 values: they come as they are), passkeys into the base's table (AUTH-17), the security history by person; owner to `admin`, the rest to `member`. Counts per table old and new | a throwaway copy imports, every test person signs in with password and code and with a passkey |
| 3b | **The issuer** in `Service/Hub` + raw doors (`/.well-known/openid-configuration`, `/oidc/authorize`, `/oidc/token`, `/oidc/jwks`, `/oidc/end-session`, back-channel logout): ported from `OidcIssuer`, `OidcService`, `OidcKeys`, `OidcLogoutService`, `OidcRules`, `OidcTokens` (about 1 600 lines). The signing keys are carried and re-sealed with the new key; the issuer address stays the old one | a base app on the test stack signs in through the new JulOS and finds its person by the same `sub` (**built 2026-12-07, awaiting review**: the whole flow, PKCE, the wrong address, the back-channel logout and the carry-over of apps, roles and keys by the import are tested against PostgreSQL 16, including a second JulOS host as an app of the centre, `IssuerHubClientTests`; not run: a real browser, a real app, Docker, the walkthrough. Decisions 11 to 17 of `docs/DECISIONS.md`: three questions to the owner and the base chief chat stand there) |
| 3c | **Apps and roles per app** (pages of `Hub`): the registered apps (`oidc_apps`), the role of each person per app (`oidc_roles`), the owner who inherits `admin` everywhere, the statement keys for the `ai` app's tool calls | the old app list and roles show the same in the new JulOS (**built 2026-12-07, awaiting review**: the pages `/centre/...` for the owner alone, the signing of statements, the owner as a setting carried by the import; decisions 18 to 21 of `docs/DECISIONS.md`; tested against PostgreSQL 16 through the real pages and a second JulOS host as an app whose tool door takes the statement; not run: a real browser, Docker, the walkthrough pictures, the sign-in with a real app. The "chat" mode of statements and the door that decides what is signed are step 4) |
| 3d | **Invite per app:** an administrator invites a person to one or more apps; the base's invitation link (AUTH-11) makes the account at JulOS, and the person gets the chosen role in exactly those apps. A person sees and opens only apps they have a role in | an invited test person sees only their apps (**built 2026-12-07, awaiting review**: the invitation `/invite` for the owner (any role, with a proof) and for members (the default role of an app whose mode lets members invite), the roles are written by the base's hook in the transaction of the finish; tests green against PostgreSQL 16, the walkthrough was not run; decisions 28 and 29 of `docs/DECISIONS.md`) |
| 3e | **Self-registration per app,** a switch per app, off by default: on, a stranger can make an account at JulOS for that app alone (with password and code, limited per address). **This needs AUTH-11 changed in the base** (today only an administrator adds a person): the base thread built it as AUTH-11 / decision 401 (base 2.0.0-dev.17). Then the security review of 3a to 3e | registration works only for an app whose mode lets strangers in; the review has no open finding (**built 2026-12-07, awaiting review**: four modes PER APP instead of a switch (invite, members, approval, open; default invite), `/register?for=<client id>`, a request that waits for the owner (mode approval), the default role per app; the review is `docs/SECURITY-REVIEW-3.md`: no open high finding, five open notes for the owner; decisions 28 to 30) |

What step 3 does not do: app links and install codes (step 4), the desktop (step 5).

**Step 4, the door of the AI app's tool calls (built 2026-12-07, awaiting review; decisions 22 to 27 of `docs/DECISIONS.md`).** The addresses, the statements and the approvals of the old JulOS moved onto the base's connect (the AI app is the connected app with the scope `tools` at the address of the setting `tools.ai_origin`), with the new third choice **"Für diesen Chat"**: the person's yes for all normal tools of one app for one chat, until the chat ends and 24 hours at most (statements in the mode `chat`, base decision 394); dangerous tools always ask. Pages `/approvals`, `/approvals/<id>`, `/approvals/chats`, `/approvals/clients` and, for the owner, `/centre/tools`; migration `003_tools.sql`. Tested against PostgreSQL 16 (52 tests more, 148 in all) including a second JulOS host whose base tool door takes a statement in the mode chat. Not built: the push notice of a request (step 5), the app links that replaced `tool_apps` (decision 24, removed by 106), the block of a client, JulOS's own tools door `POST /api/tools/v1`. Not run: a real browser, Docker, the walkthrough pictures, the AI app itself against this door. Sessions are not carried (one new sign-in).

**Step 4, app links and install codes (built 2026-12-07, awaiting review; decisions 32 to 36 of `docs/DECISIONS.md`).** Slices S1 to S3 on base 2.0.0-dev.21: an app connects at `/connect` with `tools`, `signin`, `notify` and `ai`; the base's hooks `OnGranted`, `OnChanged` and `Install` make, renew and withdraw the sign-in client and the entry at the AI app inside the exchange (`signin {issuer, clientId, clientSecret}` and `ai {base, key}` in the answer); unlinking blocks the client, ends its sessions with a logout token and ends the yes for its chats. The stopgap `tool_apps` (decision 24) is gone (decision 106, migration 013): the address and the `app` id of an app come from its live link with the right `tools` (decision 32). Install codes (`/centre/install`, step-up): once, 30 minutes, one origin, a replay revokes only its own generation, a live link is replaced only by the store that installed it, JulOS's own and the AI app's origins are refused, `install.json` at an app's first start works. Migration `006_app_links.sql`. Tested against PostgreSQL 16 (23 tests more, 200 in all, all green) including a second JulOS host that links itself from `install.json`. Not built here: the push notice of `notify` (step 5). Not run: a real browser, Docker, the walkthrough pictures, a real AI app (the entry call is `IAiEntries`, tested with a stand-in; its HTTP form `AiEntriesHttp` has not met a real AI app). Open owner points: whether JulOS should ask the AI app for entries at all (recommended yes), and what `notify` means before step 5.

**Step 4, the store and the import of links (built 2026-12-07, awaiting review; decisions 37 to 40 of `docs/DECISIONS.md`).** Slices S4 and S5. `/store` (the owner alone) shows docker-app's catalog and proposes the address and the reach; one click with a proof installs: JulOS mints the install code for that origin, docker-app does the work, a worker follows the job and `/store/installs/<id>` shows its steps and, when docker-app asks something, the link to answer it there. Uninstall tells docker-app first and then revokes the link, reinstall replaces. docker-app is a connected app with the scope `install` (the base's `/settings/connect`) at the setting `store.dockerapp_origin`. The account import now carries the live app links as connected apps (generation, sign-in client, entry at the AI app) WITHOUT their keys (the base takes `cak_` keys only: each app reconnects once) and `ReadAppOrigins` gives step 5 the list for `DeskOptions.AppOrigins`. Migration `007_store.sql`. Tested against PostgreSQL 16 with a stand-in for docker-app that follows its contract (see the test count in the changelog). Not built: `app_notify_choice` (counted in the import, left for step 5), a live stream on the progress page (a reload shows the next report). Not run: a real browser, Docker, the walkthrough pictures, a real docker-app. Open owner points: the roles an installed app gets (now `admin,member`), and the back-channel logout address, which an install code cannot set, so the owner sets it on the app's page afterwards.
**Step 4, the store and the import of links (built 2026-12-07, awaiting review; decisions 37 to 40 of `docs/DECISIONS.md`).** Slices S4 and S5. `/store` (the owner alone) shows docker-app's catalog and proposes the address and the reach; one click with a proof installs: JulOS mints the install code for that origin, docker-app does the work, a worker follows the job and `/store/installs/<id>` shows its steps and, when docker-app asks something, the link to answer it there. Uninstall revokes the link and tells docker-app, reinstall replaces. docker-app is a connected app with the scope `install` (the base's `/settings/connect`) at the setting `store.dockerapp_origin`. The account import now carries the live app links as connected apps (generation, sign-in client, entry at the AI app) WITHOUT their keys (the base takes `cak_` keys only: each app reconnects once) and `AppOrigins` gives step 5 the list for `DeskOptions.AppOrigins`. Migration `007_store.sql`. Tested against PostgreSQL 16 with a stand-in for docker-app that follows its contract (see the test count in the changelog). Not built: `app_notify_choice` (counted in the import, left for step 5), a live stream on the progress page (a reload shows the next report). Not run: a real browser, Docker, the walkthrough pictures, a real docker-app. Open owner points: the roles an installed app gets (now `admin,member`), and the back-channel logout address, which an install code cannot set, so the owner sets it on the app's page afterwards.

**Step 5, the desktop and the messages of apps (built 2026-12-07, awaiting review; decisions 60 to 69 of `docs/DECISIONS.md`).** 5a: `/` is the base's desktop (`Workspace.Desktop`, `DeskFrame`) with the person's apps (the apps they have a role in, the owner every app that is on), JulOS's own places, the windows of this device, the widget picker and the search of every source; `DeskOptions.AppOrigins` and `Apps` come from `DeskMemory` (read at the start, after a link changes and every 20 seconds), never from a request; what the start page showed is `/apps`. 5b: `POST /api/apps/notify`, the door the outbox of every connected app (`HubMessageFlusher`) calls, behind the connect right `notify`, 8 KB, only people with a role in THAT app, delivered through the base's `Notifier` (bell and push), history lines without text; and a request for an AI approval is told to the person (`/approvals/<id>`, once, keyed by the request). 5c: a worker reads the `/api/about` of the framed apps every 5 minutes (bounded, guarded) and the desk offers their widgets. 5d (own widgets) was dropped by the owner on 2026-12-08: JulOS shows only the widgets of the other apps. Tested against PostgreSQL 16 (19 tests more, 277 in all, all green; one run of the whole suite showed `AgentLinkTests` red once under load and green alone and on the next run). Not run: Docker, a real browser (the desk's script, the windows, the frames of real apps and the phone's launcher are not seen), the walkthrough pictures, a real `HubMessageFlusher` against the door (the answer follows its reading by hand), a real app's `/api/about`. Not built: icons of other apps (every tile has JulOS's icon, decision 64: a part for fetching and keeping a foreign icon), the choice "from the app itself" and quiet hours of the old gateway (decision 66), `Embeddable`.

**Step 9a, the backup (built 2026-12-08, awaiting review; decisions 70 to 81 of `docs/DECISIONS.md`, `docs/BACKUP.md`).** `Data|Logic|Service|Pages|Integrations|Workers/Backup`, migration 010: the daily dump of the whole database to `/backup` (gzip, one snapshot, `.sha256`, retention), a folder as second target (read back and compared; no SFTP yet), the weekly restore test in a throw-away schema, the recovery key (shown once, only the wrapped key kept), the page `/settings/backup` (owner of the centre), five settings, and `dotnet JulOS.dll backup create | restore` with the safe restore (nothing changes until every sealed value opens with the key that is to apply; `SealedColumns` is the one list, with a schema-walk test). The mounted `/backup` is the written exception to OPS-01/OPS-02 above. Not done: SFTP target, the switch of the old backup folder, the walkthrough of the page.

**Step 9b, the settings of the old JulOS (built 2026-12-10, awaiting review; decisions 82 to 87, `docs/IMPORT-SETTINGS.md`).** The import reads `instance_settings`, `user_settings` and counts `user_wallpaper` (tolerant of a copy without them); `SettingsMap` is the one table (carry, carried earlier, left out with a reason), `SettingsPlanner` converts and passes every value through the NEW rule, `SettingsWriter` writes by the person's kept id in the import's transaction and words the report (carried, left out, refused, unknown). Carried: `lang`, scheme, colour, the dock side, trusted proxies. Not carried: remote/files/modules/MCP keys, the keys wrapping the old secret key, the plain key copy. Wallpapers: counted, a gap of the base. Not done: the pages of the new settings were not looked at with imported values.

## Environment variables (65) to settings

OPS-02 allows no variables in the Compose file and OPS-03 reads only `BASE_DB`, `BASE_DB_PASSWORD_FILE` and `BASE_DATA` from outside.

| Group | Variables | New |
|---|---|---|
| Database, data, setup, keys | `JULOS_DB`, `JULOS_DATA`, `JULOS_SETUP_CODE`, `JULOS_SECRET_KEY` | the base's `BASE_DB`, `BASE_DATA`, setup code and key file |
| Proxy, public address | `JULOS_TRUSTED_PROXIES`, `JULOS_PUBLIC_URL` | the base's settings (trusted proxies) + `Settings` |
| Remote picture and sessions | `JULOS_CODEC`, `JULOS_ENCODER`, `JULOS_VAAPI_DEVICE`, `JULOS_RDP_GFX`, `JULOS_RDP_TRACE`, `JULOS_STREAM_*`, `JULOS_MAX_SESSIONS_PER_USER`, `JULOS_ALLOWED_HOSTS` | settings of the installation with rules (OPS-03); the device path of VAAPI stays a fixed path in the image |
| Clipboard, uploads, files | `JULOS_CLIP_*`, `JULOS_UPLOAD_DIR`, `JULOS_FILES_*`, `JULOS_DRIVE_ROOT` | settings; the folders become fixed paths under `BASE_DATA` |
| Backup | `JULOS_BACKUP*` (14) | settings of `Backup`; key and SFTP key as files under `BASE_DATA` |
| Agent, host actions, net tools | `JULOS_AGENT_SOCKET`, `JULOS_HOST_ACTIONS`, `JULOS_NETTOOLS` | settings; the socket a fixed path |
| Modules | `JULOS_CADDY*`, `JULOS_DDNS*`, `JULOS_SERVICES*` (19) | dropped |
| Build | `JULOS_BUILD_DATE` | the base's version and build id |

## Workers

| Old | New |
|---|---|
| `BackupWorker`, `SftpBackupTarget` | `Workers/Backup`, `Integrations/Backup` |
| `HostSamplerWorker`, `AlertWorker` | `Workers/Hosts` |
| `SessionPurgeWorker` | the base's own purge |
| `TicketSweepWorker` | `Workers/Remote` |
| `DdnsAutoWorker` | dropped |

## The browser side (about 33 800 lines)

| Old files | New |
|---|---|
| `desktop*.js`, `dock-side.js`, `app-icons.js`, `icon-picker.js`, `desktop.css`, `dialogwin.css` | the eight desktop parts of the base (step 1): app grid, dock, search, windows, context menu, notifications, app switcher, widget tile. JulOS keeps only its wiring |
| `desktop-remote*.js`, `codecs.js`, `clip*.js`, `audiodiag.js`, `bar-status.js`, keyboard and touch files | the remote workspace, moved as it is |
| terminal files | the terminal workspace, moved as it is |
| `files-*.js`, `files.css`, `editor*` | the file workspace, moved as it is |
| `host*.js`, `hosts.js`, `heimnetz.js`, `alerts.*`, `approvals.*`, `account.js`, `appearance.js`, `folders.js`, `folder-dialog.js`, `ai.*`, `apps-link.*`, `confirm.js` | ordinary server pages of the base: the script goes; a live part is a `Deferred` or a stream |
| `i18n*.js` | `Texts/de.txt`, `Texts/en.txt` (keys of the workspaces stay in the script where the base allows) |

## Rules of the base that do not fit yet

| Rule | Why it does not fit | Way |
|---|---|---|
| PAGE-01 | desktop, remote picture, terminal, explorer are script by nature | exception "workspace" in the base (answer 2, step 1) |
| CODE-02 | SSH.NET; Fido2 | Fido2 into the base (answer 3); SSH.NET a written JulOS exception |
| SHELL-01 | JulOS is the shell of the family: its desktop has no left menu and no pill | the eight parts as a "desktop" shell of the base (step 1); the ordinary pages of JulOS use the normal shell inside a window |
| OPS-01, OPS-02 | the server runs as the user of the graphic session (agent socket, photo folder), mounts an upload and a backup folder of the host, and has an init container for the data volume | **a written exception for JulOS** (the owner, 2026-12-07): it runs as the user of the graphic session and mounts the host's upload and backup folders, written down in `docs/DECISIONS.md` with its reason; the rest of the Compose file stays minimal. Going through the agent instead can be a later step of its own |
| OPS-03 | 65 variables | settings, table above |

## Keeping JulOS running during the move

- From step 2 the old projects get **fixes only**. Every fix of the old code gets one line in [PORT-LIST.md](PORT-LIST.md) (made
  with step 2), and the new code takes it over before the switch.
- The new JulOS runs on the dev machine on a test port with its own database, filled by the import from a copy.
- The switch needs the owner's yes: backup, stop the old one, last import, Caddy points the address at the new container, everyone
  signs in once, every app is checked. The old container and database stay stopped for 14 days as the way back.
