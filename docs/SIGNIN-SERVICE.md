# The sign-in service (design; steps 1 and 2a built, nothing deployed)

**Status:** design A1, reviewed; step 1 is built (section "Step 1, what moved" below, decision 127); step 2 is half built: the part that makes the service safe beside JulOS and fillable from JulOS's data (2a, section "Step 2a" below, decision 131), while the admin API and the signing door (2b) are not; steps 3 to 6 are not. The decision behind it is that sign-in must keep working while JulOS is updated or broken.

## Goal

Sign-in becomes a small service of its own, beside JulOS:
- its own container and its own database;
- updated rarely, under a guard that rolls back by itself;
- an update or fault of JulOS no longer stops anyone from signing in to the other apps.

The apps notice nothing:
- the issuer address stays `https://os.<domain>`, so no app is linked again;
- passkeys keep working;
- the sessions of the people continue.

## What moves and what stays

| Moves to the sign-in service | Stays in JulOS |
|---|---|
| The issuer: discovery, JWKS, authorize, token, userinfo, end-session, back-channel logout delivery | The desktop, the store, the machines, the vault, approvals, backups, notices |
| People: accounts, passkeys, remembered devices, sign-in steps, hub sessions | The administration pages (`/centre`, `/people`, `/invite`): they call the service's admin API |
| Clients (the apps and their roles per person), codes, tokens, refresh tokens | The tool door and the approvals: they ask the service to sign a statement |
| The signing keys and the tool statement signing | App links (the keys apps use for JulOS's own doors) and the store |
| Registration modes, invitations, requests to join (they decide who may sign in) | The person's JulOS data (desk, hosts, grants): keyed by the same user id |

**Why the line runs there:**
- Everything a sign-in needs at the moment of signing in is in the service.
- Everything that is only reached after signing in stays in JulOS.
- Keeping that set small keeps the service small, and it rarely needs a change.

## One code base, two programs

- The service is a second entrypoint, `src/JulOS.SignIn`, built from the same source tree as JulOS: the issuer code in `Logic/Hub`, `Service/Hub`, `Data/Hub` and the access code move into a shared project. It is NOT a copy (C-14).
- It has its own image: `ghcr.io/juloc/julos-signin`, with a version of its own that changes only when its code changes.
- `scripts/check-app.sh` and the tests cover both programs.

## Data and ids

- The sign-in database gets the base account tables and the issuer and access tables. The user ids and the subs stay exactly as they are.
- JulOS keeps its `users` table with the same ids, as any app linked to a hub does. A person is matched by the sub. JulOS's own rows (hosts, grants, desk) need no change, because their `user_id` stays valid.
- Passwords, passkeys and remembered devices live only in the sign-in database after the move. JulOS has no local sign-in of its own any more; it signs in through the service like every other app.

## One address: routing

Caddy sends these paths on `os.<domain>` to the sign-in service; everything else stays with JulOS:
- `/.well-known/openid-configuration` and `/oidc/*` (the issuer);
- `/sign-in`, `/sign-out`, the passkey paths, `/account/*` (the person's own sign-in settings);
- `/api/admin/signin/*` (the admin API, internal only, see below).

**Rules for sharing one origin:**
- The passkey relying party stays `os.<domain>`, so every passkey keeps working.
- The two programs use different cookie names, and each sets only its own.
- Both send the same strict security headers.
- An XSS in JulOS could reach the service's pages on the same origin. JulOS keeps the rule that no markup is ever made from text (SEC-05).

**Later choice:** a separate origin (`id.<domain>`) would isolate the service fully, but it changes the issuer address, so every app would have to be linked again. That is not part of this step.

## Sessions

- A person signs in at the service. JulOS gets its own session through the same code flow the apps use. It is silent, because the person has just signed in.
- Sign-out at the service sends the back-channel logout to JulOS like to every app.
- A JulOS restart ends no one's sign-in to other apps.

## Tool statements

The apps check a tool statement against the issuer's JWKS, so the statement is signed by the service. JulOS asks for it on an internal door:
- the door is reachable only on the private network;
- it answers only JulOS's own service key, which is made at setup and stored sealed on both sides;
- its body is what `ToolSigner` signs today.

**When the service is down:** JulOS cannot sign statements, so tool calls wait. Sign-in is still the more important of the two.

## Admin API

- JulOS's administration pages call `/api/admin/signin/*` on the private network with the person's session token.
- The service checks the person's rights itself, with the same rules as today (owner only for the centre and the strong rights).
- The API covers: the list of apps and their roles, people and invitations, registration modes, keys, and the owner setting.

## The move, step by step, each with its way back

| Step | What happens | Way back |
|---|---|---|
| 1 | Shared project and the second program; JulOS still serves everything; tests green for both | Not deployed; nothing to undo |
| 2 | A copy command: JulOS database → sign-in database (accounts, passkeys, issuer, access; not the sessions), with a check that counts and hashes every table. 2a built (cookie names, owner rule, `signin-copy`); 2b not (admin API, signing door) | Delete the sign-in database |
| 3 | A trial on a sealed copy of the live data: both programs start, an app signs in through the service, a tool statement verifies, a JulOS restart does not stop sign-in | Throw the copy away |
| 4 | The cutover: a short write stop, a last copy, the Caddy routes switched to the service, JulOS's sign-in pages switched off | Switch the routes back; JulOS still has its own tables, untouched since the stop |
| 5 | Two weeks of watching: sign-ins, logout delivery, tool statements, errors | As in step 4, plus a copy of the changes made in the service back into JulOS (the copy command runs the other way) |
| 6 | Dropping the sign-in tables from JulOS, only with the owner's yes | The backup of the day before |

## Updates under guard

- The service is updated by docker-app's guarded update:
  1. a backup of the sign-in database;
  2. the new image starts;
  3. a health check (discovery, JWKS, a test sign-in of a probe client).
- If the check fails, the old image and the backup come back by themselves.
- JulOS updates no longer touch the service.

## Risks

- **Two programs on one origin** need careful routing. A wrong route sends a person to the wrong program. Step 3 tests every route.
- **The internal signing door** is a new door; it gets its own security tests.
- **Mid-copy changes:** a person who changes a passkey during the copy loses that change. The cutover therefore has a short write stop.

## Decided

1. The cutover happens as soon as the trial on the sealed copy is green, at any time of day.
2. The person's own sign-in settings (passkeys, devices, password, authenticator) move to the service's pages, in the same kit look, so they work while JulOS is down.

## Step 1, what moved

Built on branch `feat/signin-service-1`. JulOS behaves as before (all its tests are green, its migration history is the same); `JulOS.SignIn` exists and is tested, but no Compose file runs it.

### The map: what belongs to sign-in

Sign-in = what a person or an app needs at the moment of signing in (the issuer), what decides who may come into an app, and the one place the keys are used. It moved to the shared project `src/JulOS.Core` (namespaces kept: `JulOS.Hub`, `JulOS.Access`, `JulOS.Hosts` for `Hits`).

| Layer | In `JulOS.Core` (sign-in) | Stays in JulOS |
|---|---|---|
| `Data/Hub` | `IssuerRecords`, `IssuerPaths` (the routes and `RawDoors`), `CentreRecords` (the app, key and input records both halves use), `ToolStatementRecords` (the signer's request and answer) | `HubPermissions` (the permission of the centre's pages), `AppDetail` (an app with its link: it names `LinkView`) |
| `Data/Access` | `AccessRecords` | none |
| `Logic/Hub` | `IssuerFlow` (codes, sessions, back-channel queue), `IssuerTokens`, `TokenMint`, `IssuerKeys`, `IssuerApps`, `IssuerSettings`, `IssuerCentre`, `IssuerRules`, `IssuerNet`, `IssuerOwner`, `KeyedLock`, `StandardClients`, `AppDeclaration`, `AppRegistry` and `AppRules` (the writes and the form of an app: `AppJoin` and `StandardClients` use them), `ToolSigner`, `ToolModeRules` (pure; the signer names the mode) | `OwnerMemory` (the menu's check), `PersonSubs` (the doors of the vault and the machines, and it reads `app_links`) |
| `Logic/Access` | all six: `RegistrationModes`, `AccessRules`, `AccessStore`, `AppInvites`, `AppJoin`, `JoinHook` | none |
| `Logic/Hosts`, `Workers/Hosts` | `Hits` (the limit by count that the ask for access uses) and `HitsSweepWorker` (registered once, in `AddSignIn`) | the rest of the machines |
| `Service/Hub` | the doors: `ReadDiscovery`, `ReadJwks`, `CheckAuthorizeRequest`, `IssueAuthorizationCode`, `ExchangeAuthorizationCode`, `RefreshAccessToken`, `ReadUserInfo`, `ReadSignOut`, `ConfirmSignOutHint`, `SignOutThroughApp`, `DeliverLogoutTokens`, `ReadAppName`, `IssuerDoors` (the raw routes), `IssuerAddress`, `Unavailable`, `CentreErrors` | the administration: `ReadCentre`, `ReadApp`, `ReadOwnerChoices`, `RegisterApp`, `UpdateApp`, `NewAppSecret`, `SetAppEnabled`, `DeleteApp`, `SetAppRole`, `SaveCentreAddress`, `SetCentreOwner`, `RotateSigningKey` (they become calls to the admin API in a later step); `RequestToolStatement` (the tool door) is JulOS's too and calls the signer |
| `Service/Access` | `AskServices` (`ReadAskState`, `RequestAppAccess`: the button on the "no access" page) | `InviteByOwner`, `InviteByMember`, `ReadInviteChoices`, `SetAppRegistration`, `ApproveAppRequest`, `RefuseAppRequest`, `ReadRequestNotices` (the administration) |
| `Pages/Hub` | `IssuerPages` (problem, no access, signed out, end-session confirm) | the pages of `/centre/...` |
| `Pages/Access` | none | the pages of the apps' registration, requests and invitations (administration) |
| `Integrations/Hub`, `Workers/Hub` | `IssuerHttp`, `LogoutDelivery`, `IssuerLogoutWorker` | none |
| `Workers/Access` | none | `RequestNoticeWorker` (tells the owner of a request; see "What step 2 needs") |
| `Migrations` | `001_person_sub`, `002_issuer`, `004_access`, `012_request_notice`, `014_request_refusals`, `021_standard_clients` (moved to `src/JulOS.Core/Migrations`; JulOS embeds them in its set `julos` under the same names, the service in its set `signin`) | the other fifteen |

The sign-in pages the person sees (sign-in, passkeys, account, registration, the invitation link) are the base's, not JulOS's; both programs get them from `AddBase`.

### The map: what sign-in code depends on outside sign-in

Found by moving the files and building; the list is complete for step 1.

| Dependency | Where | How it is cut |
|---|---|---|
| The AI app's `azp` in the discovery (`ToolSettings.AiOriginAsync`, `ToolRules.Azp`) | `ReadDiscovery` | the interface `IAiAzp` in the shared project; JulOS answers with `ToolAiAzp` (its setting `tools.ai_origin`), `JulOS.SignIn` with `NoAiAzp` (no `julos_ai_azp` in its discovery) |
| The limit by count `Hits` (namespace `JulOS.Hosts`) | `RequestAppAccess` | `Hits` and its sweep worker `HitsSweepWorker` moved to the shared project with the same namespace; `AddSignIn` registers both, so each program sweeps once |
| The records of a tool statement and the mode enum (`ToolStatementRequest`, `ToolStatement`, `ToolMode`) | `ToolSigner` | moved with the signer (they belong to signing) |
| The records and rules of the administration (`AppView`, `AppInput`, `AppRegistry`, `AppRules`, `IssuerOwner`, `CentreErrors`) | `AppJoin`, `JoinHook`, `AccessStore`, `IssuerApps`, `AppDeclaration` | moved: they are the writes of the same tables |
| The classes the base maps as pages | the four pages of `IssuerPages` | see "The one limit of the base" |

There is NO dependency on the store, the desktop, the machines (except `Hits`), the vault, the backup or the notices, and none on the links. The other direction exists and stays: JulOS code that reads or writes the sign-in tables (the tool door, `LinkStore` and `LinkHooks` for the sign-in client of a link, `AppOrigins`, `DeskMemory`, `ResolveNotice`, `PersonSubs`, the import, the sealed-column list of the backup). That is the list of places that need an answer when the tables leave JulOS's database (step 2 and 4).

### The one limit of the base

The base finds the services, pages, texts, files and migrations of ONE assembly, the program's own (`BaseAppOptions.Assembly`). Code in a shared assembly is therefore not found by itself. Without editing `base/`:
- **Services:** `SignInParts.AddSignIn` (in the shared project) registers the services of the shared assembly the way the base registers the app's (the same test, `Service<,>`), together with the stores, the hook, the HTTP client and the logout worker. JulOS and `JulOS.SignIn` both call it after `AddBase`.
- **Pages:** the four pages are abstract classes in the shared project (route, permission and budget as attributes, which are inherited); `src/JulOS.Core/ProgramParts/SignInPages.cs` declares the classes the base finds, and is compiled into BOTH programs (a link in each project, not a copy). They are `internal`, so the two programs never name each other's.
- **Texts and the look:** one file per language per assembly, so `JulOS.SignIn` embeds JulOS's own `Texts/de.txt`, `en.txt` and `Assets/app.css` by link (it has no use for the other texts; they cost a little memory). Splitting the texts of sign-in into their own file needs a base that reads texts from more than one assembly of the app: **a question for the base chief chat** (an option `BaseAppOptions.MoreAssemblies`, or the same rule as for the module texts).

### The seams

- `IAiAzp` (`JulOS.Hub`, in `ReadDiscovery.cs`): `ToolAiAzp` in JulOS, `NoAiAzp` in the service. In a later step the service reads the same setting itself, or JulOS tells it.
- `SignInParts.AddSignIn` / `SignInParts.StartAsync`: the one place both programs take the sign-in code from; a test registers its own `IssuerHttp` first (`TryAdd`).
- `InternalsVisibleTo` for `JulOS`, `JulOS.SignIn` and the tests: what was `internal` to JulOS stays internal to the family of the three.

### What `JulOS.SignIn` serves

- Discovery (`/.well-known/openid-configuration`) and `/oidc/*`: JWKS, authorize, token, userinfo, end-session, and the pages problem, no-access, signed-out, end-session/confirm.
- The base's pages for signing in and out, the setup and emergency doors, `/account/*` (password, authenticator, passkeys, devices, remembered devices), `/people` and the invitation (`/people/invite`, `/invite/{token}`), `/register?for=<client>`, `/api/health` and `/api/about`, the files and the service worker.
- Not served (404): `/`, `/store`, `/centre`, `/hosts`, `/approvals`, `/settings`, `/desk/*`, `/api/tools`, `/api/vault`, `/api/agent`, `/api/hosts` and `/api/store` (the test asks for the first, the endpoint list is checked for the others).
- An app id of its own, `julos-signin` (since step 2a; step 1 had `julos`), so its cookie names differ from JulOS's (see "Step 2a"), the settings `oidc.issuer` and `oidc.owner`, registration role `member`, its own database (`BASE_DB`) with the base's tables and the six scripts above (set `signin`), and no worker but the delivery of logouts and the sweep of the counters. Its version is its own (`0.1.0-dev.1`).
- Image: `docker build --target signin .` (a second target of the `Dockerfile`; the default target stays JulOS). No Compose file runs it.

### What step 2 needed, and what is done

- **DONE (2a): the copy command** of the tables, `julos signin-copy` (section "Step 2a", decision 131). The six scripts are the same in both sets, so the table definitions already agree; `person_sub` and the `users` ids are what the subs hang on.
- **OPEN: who tells the owner of a request to join:** `RequestNoticeWorker` runs only in JulOS. A request made at the service is stored with `notified = false`, and once the tables are in the service's database the worker has to run where the rows are. Not decided in 2a; it goes with the admin API (2b): either the service runs the worker or JulOS asks the API.
- **OPEN: `IAiAzp`:** the service needs the answer of `tools.ai_origin` to keep `julos_ai_azp` in its discovery after the cutover (the copy does not bring that setting: it is JulOS's).
- **OPEN (2b): the admin API (`/api/admin/signin/*`) and the internal signing door:** the services of the administration and `RequestToolStatement` call the stores in JulOS's database today.
- **OPEN: the routes on Caddy, and a decision about the texts file** (the base reads the texts of the part now, decision 130; only the service's own two empty files remain).
- **DONE (2a): its own cookie names.** See "Step 2a".
- **DONE (2a): the owner-only rules in the service.** See "Step 2a".
- **DONE (2a): `oidc.issuer` and the other settings the service reads** come with the copy (the issuer address, the pinned owner, `site.address`, the trusted proxies, the registration mode, the time zone); the admin API need not put them there.
- **DONE (decision 130): the linked-pages workaround is gone:** the base has `PartAssemblies` (base decision 791), so the base finds the pages, services and texts of the shared assembly itself.

## Step 2a, what was built

Built on branch `feat/signin-service-2a`. Nothing is deployed; JulOS behaves as before (its tests are green, its migration history and its cookies are unchanged).

### Its own cookie names

- The base names every cookie from the app id (`Cookies.Name`: `<id>_sid`, `_step`, `_device`, `_hint`, `_lang`, ..., with the prefix `__Host-` over https) and `BaseAppOptions` has no prefix option, so the id is the handle. `JulOS.SignIn` has the id **`julos-signin`** (JulOS keeps `julos`): `__Host-julos-signin_sid` against `__Host-julos_sid`, and the same for every other kind of cookie. A test (`SignInServiceTests`) asks every cookie name the base makes and finds no name the two programs share.
- The **passkey relying party stays `os.<domain>`**. It does not follow the app id: the base takes the RP id and the origin from the setting `site.address` (`PasskeySite`), which the copy brings over. A passkey record copied into the service therefore keeps working at the same address (test: the service reads `os.example.com` from the copied setting).
- **What a person notices after the cutover:** the service does not read JulOS's session cookie (another name), so **everyone signs in once** at the service (password or passkey), and **anyone with an authenticator enters a code once per device** (the remembered-device cookie has the new name too). Sessions, remembered devices and half-done sign-ins are therefore **not copied** (they are dead in the service; see the copy below). Sessions of the apps are their own and go on. This is the price of two programs on one origin; it is not the "sessions continue" of the design's goal for the issuer's own session, and the chief should decide whether it is acceptable (the alternative is to read JulOS's cookie in the service, which is the very sharing the design forbids).

### The owner rule in the service

- The service pins the owner by the same setting as JulOS (`oidc.owner`, `IssuerOwner`, the same SQL); the copy brings the row (a source without a row gives the same owner on both sides: the oldest active administrator).
- It has no centre, no app links and no connect pages (a test asks the routes), so the strong rights of decision 122 (`agent`, `hosts`, `vault`, `aihost`, `ai`) cannot be given there; the grant hook that guards them stays in JulOS.
- What is left to guard is `/people` of the base, which any administrator holds. The base has no hook before a change of a person (`IPersonChanged` comes after the commit, `PeopleService` is sealed), so `PeopleOwnerGuard` (`JulOS.Core`, a middleware between `UseBase` and `MapBase`, only in the service) answers 403 before the page, the "Really?" step or any service runs, to an administrator who is not the owner and:
  - gives the role `admin` (a new person, or the change of a role to it; a form that names the role twice counts as the strongest; a body that is no small form is refused), or
  - touches the owner or a person who holds `admin` (role, block, unblock, delete, a new invitation, approve, refuse).
  - The **owner** is held back on their own account only: no role other than `admin` (a form that names a second, weaker role counts as the weaker), no block, no deletion of themself (403 before the page). The owner pin moves only by the setting `oidc.owner` (its existing path), never by a post at `/people`.
  Everything else of the pages stays an administrator's (members and viewers are added, changed, blocked and deleted as in JulOS), and the page of a member's own invitation is untouched. The rule itself is `PeopleOwnerRule` (pure, in `JulOS.Core`); tests: `SignInOwnerRuleTests`.
- Not the same as JulOS: JulOS lets a second administrator use `/people` fully; the service is stricter there on purpose (decisions 18 and 122, decision 131). When the pinned person is gone, blocked or no administrator any more nobody is owner and no other administrator gives `admin` (decision 18); the way out is the same (remove the row `oidc.owner`).

### The copy command

`julos signin-copy`, run in JulOS (`docker exec ... dotnet JulOS.dll signin-copy ...`; the settings of JulOS's own container apply: `BASE_DB`, `BASE_DB_PASSWORD_FILE`, `BASE_SECRET_KEY`, `BASE_DATA`):

```
dotnet JulOS.dll signin-copy --to "<connection string of the service's database>" [--replace]
dotnet JulOS.dll signin-copy --to-file FILE [--replace]            # the connection from a file: a process list shows an argument
dotnet JulOS.dll signin-copy --to "<connection>" --reverse               # the way back (no --replace: it never deletes)
```

**Before the first copy:**
1. Start the service once against its empty database (`BASE_DB`): it makes its own tables and writes a setup code to its log; then stop it. The copy refuses a database whose tables are not there (`target_not_ready:<table>`) or whose columns differ (`schema_differs:<table>`: the two programs are not of the same scripts).
2. Put the secret key in place **before** the service starts again (next section).

**What is copied** (`CopyPlan`, the one list, in the order rows can be written):
- the tables of the six scripts of the set `signin`: `person_sub`, `oidc_apps`, `oidc_roles`, `oidc_codes`, `oidc_tokens`, `oidc_grants`, `oidc_logouts`, `oidc_keys` (the sealed signing keys), `app_invites`, `app_requests`, `app_request_refusals`, `oidc_app_permissions`, `oidc_refresh`;
- the accounts of the base that signing in needs: `users` (names, password hashes, sealed authenticator secrets, roles), `recovery_codes`, `account_audit` (the history of sign-ins), `passkeys`, `invites`, and `user_settings` (only `lang`, `scheme`, `accent`, `density`, `zone`, `zone_device`);
- the instance settings the service reads (`instance_settings`, only `oidc.issuer`, `oidc.owner`, `site.address`, `proxy.trusted`, `people.registration`, `zone`).

Not copied, on purpose: `sessions`, `remembered_devices` and `sign_in_steps` (dead in the service under its own cookie names, and leaving them out keeps the way back away from JulOS's session cascades: **everyone signs in once after the cutover, and anyone with an authenticator enters a code once per device**), what only JulOS uses (tools, hosts, vault, links, store, backup, notices, files, push, the AI's access tokens, the other settings), and what lives for seconds (`passkey_challenges`, `frame_handovers`, `oidc_flows`, `hub_flows`). A test keeps the list equal to the tables of the six scripts and of the service's database.

**How it runs:**
- **no key, no copy:** the command opens every sealed value with this server's key (`BASE_SECRET_KEY` or `secret.key` in `BASE_DATA`); a server without a key exits 1 with `no_key`, makes no key file, and there is **no flag** that skips the check;
- **the two ends are compared by what the server says**, not by the strings of the connections (`localhost` and `127.0.0.1`, a name and an address): the system identifier of the server (`pg_control_system()`), the oid of the database and the schema in use; equal is `same_database`. And the end that is the service must not hold a table that only JulOS has (`hosts`, `vault_entries`, `tool_clients`, `store_installs`): that is `target_is_julos` (way forward) or `source_is_julos` (way back);
- one read transaction on the source (repeatable read, read only: every table is of the same moment; JulOS may run) and one write transaction on the target; nothing is kept unless every check below holds, else the whole copy is taken back;
- a target that already holds a person is refused (`target_has_people`) unless `--replace` is given; `--replace` first takes away what the copy owns in the target, the children first;
- a row travels as JSON (`to_jsonb` out, `jsonb_populate_recordset` in), so a sealed value stays the very bytes it is: nothing is opened for the copy and nothing is sealed again; sequences are set behind the copied numbers;
- afterwards it prints, per table, the row count and the SHA-256 of the ordered rows on **both** sides (the rows in the order of their own text with a binary collation, hashed with .NET's SHA-256; the target is read again inside the write transaction), and fails (exit 1, nothing kept) when any table differs; then it opens every sealed value of the copied tables with this server's key and fails when one does not open (a wrong key would leave the service holding values it cannot read);
- it ends with `signin-copy: ok (N tables, M rows, ...)` (exit 0). A wrong call exits 2; a refusal says its code (`target_has_people`, `target_not_ready:<table>`, `schema_differs:<table>`, `same_database`, `target_is_julos`, `source_is_julos`, `no_key`, `no_key:<table>` (a table without a primary key on the way back), `tables_differ:<tables>`, `sealed_unreadable`, `database:<SQLSTATE> table:<table>`) and never prints a connection string. Of a database error only the SQLSTATE and the table are said (its message and detail may hold a value of a row); `-` is no table yet.
- **the outside sign-in door is not served by the service** (and not by JulOS: neither names an outside provider, so the base maps no `/outside/...` door; a test asserts `SignInHost.Options.Outside` is null). Nobody who comes in only through a provider can sign in at the service. So no `outside_*` table is in the plan, and when JulOS holds such people (`users.outside`) or connections (`outside_accounts`) the copy prints a `note:` with the numbers (not a refusal: the people are copied).
- it never needs the service to run, but the program that writes into the **target** must be stopped while it runs (the service before its first real start; JulOS for `--reverse`).

**The secret key (sealed values stay sealed):**
- The sealed values (`users.totp_secret`, `oidc_keys.private_sealed`) are bound to the secret key of JulOS (`BASE_SECRET_KEY`, or the file `secret.key` in `BASE_DATA`) and to the id of their row. The service must hold the SAME key: with another key every authenticator secret and the signing keys are unreadable and nobody can sign in.
- **How the key is handed over:** the owner copies the key file once to the service's data folder (or sets the service's `BASE_SECRET_KEY` from the same secret store), over a channel that is not this repository, not a chat, not a command line and not a log: for the start package, the Compose of the service mounts the same file read only (`secret.key`) from the volume of JulOS, or a copy of it that only the service can read (mode 0600). The command never prints or copies the key; it only reads it to open the copied values.
- **Mind the base:** a service that starts WITHOUT a key makes a new random key file for itself (`SecretBox.ResolveKey`) and then cannot open anything that was copied. So the key goes in before the service's first start with data, and after the copy the first thing to check is that a person can sign in (the cutover trial of step 3 does this on a copy).
- The backup of JulOS wraps the same key with the recovery key, so the recovery key of the owner restores either database.

**The way back (`--reverse`, step 5, decision 132):**
- The tables of the service (`--to` still names the service's database) are written into JulOS **by primary key** and **nothing is deleted**: a row of the service is written over the row JulOS has, or added; a row only JulOS has stays (a person made in JulOS meanwhile with their machines, a person the service deleted, the sessions of JulOS). So no cascade of JulOS's own tables (hosts, the vault, tool clients, links, sessions) is ever triggered. There is no `--replace` with `--reverse` (exit 2).
- **No instance setting is written back** (`instance_settings` goes forward only): JulOS keeps its own `oidc.owner`, `site.address`, `proxy.trusted`, `people.registration` and every other setting. The person's own settings (`user_settings`, the keys of the plan) do go back.
- The check compares the service's rows with the same rows of JulOS (by key) and fails if one differs; the number of rows only JulOS has is printed per table (`<table>  only in JulOS  N rows (kept)`), as information. A table without a primary key is refused (`no_key:<table>`). A row that collides with one of JulOS on a unique index other than its key (two people with one name) is a database error (`database:23505 table:users`) and nothing is kept: decide by hand.
- The signing keys and the history of sign-ins of the service are added to JulOS's (by their keys). Stop JulOS while it runs; take JulOS's backup first (it runs daily).
- Tests: `SignInCopyTests` (made-up install copied with counts and hashes equal; a person signs in at the service with the copied password; a copied passkey record is there and the relying party is `os.<domain>`; the copied signing key signs for the service; a target with people refused without `--replace`; a wrong key takes everything back; no key, no copy; the same database under another name and a JulOS database as target or source are refused; the round trip of the way back keeps JulOS's machines, sessions and every setting; the way back deletes nothing and counts what only JulOS has; a database error says only SQLSTATE and table; the outside note) and `SignInOwnerRuleTests`.

### Not done in 2a

- The admin API, the signing door, the routes and the deploy (2b and later), the notice of a request to join, `IAiAzp` (see the list above).
- A real WebAuthn assertion at the service with a copied passkey: the test asserts the copied record and the relying party; the check of a passkey is the base's code and is not run against a browser here.
- A check that the SERVICE's key is the same as JulOS's before the first copy (a fingerprint of the key shown by both would do; not built, nothing asked it).
