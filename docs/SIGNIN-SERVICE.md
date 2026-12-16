# The sign-in service (design; step 1 built, nothing deployed)

**Status:** design A1, reviewed; step 1 is built (section "Step 1, what moved" below, decision 127), steps 2 to 6 are not. The decision behind it is that sign-in must keep working while JulOS is updated or broken.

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
| 2 | A copy command: JulOS database → sign-in database (accounts, passkeys, sessions, issuer, access), with a check that counts and hashes every table | Delete the sign-in database |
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
- Same app id `julos` (so the cookie names and the issuer follow JulOS; the later steps decide what two programs on one origin do with it, see "One address: routing"), the settings `oidc.issuer` and `oidc.owner`, registration role `member`, its own database (`BASE_DB`) with the base's tables and the six scripts above (set `signin`), and no worker but the delivery of logouts and the sweep of the counters. Its version is its own (`0.1.0-dev.1`).
- Image: `docker build --target signin .` (a second target of the `Dockerfile`; the default target stays JulOS). No Compose file runs it.

### What step 2 needs

- The copy command of the tables. The six scripts are the same in both sets, so the table definitions already agree; `person_sub` and the `users` ids are what the subs hang on.
- **Who tells the owner of a request to join:** `RequestNoticeWorker` runs only in JulOS. A request made at the service is stored with `notified = false` and the worker of JulOS finds it through the copy or the shared database; once the tables are in the service's database, the worker (or the notice) has to run where the rows are. Decide at step 2.
- **`IAiAzp`**: the service needs the answer of `tools.ai_origin` to keep `julos_ai_azp` in its discovery after the cutover.
- The admin API (`/api/admin/signin/*`) and the internal signing door: the services of the administration and `RequestToolStatement` call the stores in JulOS's database today.
- The routes on Caddy, the cookie names (two programs on one origin must not share `julos_sid`), and a decision about the texts file (see the limit above).
- **Its own cookie and passkey-name prefix before any deploy:** the service uses the app id `julos` today, so its cookies (`julos_sid` and the others) and its passkey names are the same as JulOS's. Two programs on one origin must not share them; the service needs its own prefix, distinct from JulOS's, before anything is deployed.
- **The owner-only rules must hold in the service:** it has `/people` with administrator roles but no pinned owner of its own yet. Decisions 18 and 122 (an administrator alone is never enough for the centre's strong steps and the strong rights) must hold there too: the owner is set in the service (`oidc.owner`), and an `admin` role alone never grants what only the owner may do.
- **`oidc.issuer` in the service:** it reads the address from `instance_settings` in its own database, which is empty at first; the copy command or the admin API must put it there.
- **DONE (decision 130): the linked-pages workaround goes in step 2:** the base is getting `PartAssemblies` (base decision 791), so the base finds the pages, services and texts of the shared assembly itself. Then `ProgramParts/SignInPages.cs` (the linked pages), the registration by `AddSignIn` of the services and the linked texts of the service are removed.
