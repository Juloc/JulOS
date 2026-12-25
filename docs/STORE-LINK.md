# How the store links an app (Install and Connect)

Decision 118. The owner's goal: whoever installs JulOS gets every app installed and linked with one click, no hand step. The store (`/store`, the owner of the centre alone) has two ways to link an app, both ONE TAP on the tile: no confirm page, no "Really?" (the owner: "Ja, ein Tippen"; only reinstall and uninstall, which can lose data, still ask).

| | **Install** | **Connect** |
|---|---|---|
| For | an app the docker app does not run (a system app too; a leftover too) | an app that runs but has no live link (a system app too) |
| Tile | a small form posting to `/store/<id>/install` | a small form posting to `/store/<id>/connect` |
| Service | `InstallApp` (no step-up) | `ConnectApp` (no step-up) |
| Docker app | `POST /installs` | `POST /installs` with `"connect": true` |
| Row of `store_installs` | kind `install` | kind `connect` (migration 018 widens the check and adds `rights`) |
| Job steps | catalog, stack, ..., link, address | `link`, `restart`, `address` (`address` is `skipped` when the stack has one) |
| Data and version | new | kept |

The tap posts no address. `StoreStarter` finds it: for an Install the proposal of the docker app and Caddy; for a Connect the address the app HAS (see "The origin pitfall"), else the proposal. When no address can be found (Caddy is not connected and nothing is known) the post lands on the page of the app (`/store/<id>/install`, or `/connect`) with the reason and the form to type an address. That page also posts: a typed host is checked as it stands.

Both services are two doors to one start (C-14): the same checks (the address is not JulOS's, the AI app's, the site's or the docker app's; no job of the app runs), the same replace rule for a live link at the address (a link the store made is replaced; any other only with the box ticked on the page of the app), the same code, the same row, the same history line (`store.install` or `store.connect`, with the rights, never the code).

## The store's places, pages and one key (decisions 149 and 150)

The store has its own side list (in a window of the desk and on a wide page; the phone's "⋮"): **Store**, **Installed** (with the number of updates), **Administration**. All three are the owner's.

**`/store`** starts with the banner (only when the docker app says an app is new or just updated, within 14 days, and no search or category is chosen), then the search and the view (large or small), the categories as chips (several can be on) and the departments, each title above its well: **JulOS apps** (every entry without `foreign`), **{name} store** (the entries of a source whose `homepage` belongs to the owner of the source's `sourceUrl`, `StoreShelves.OwnerOf`), **From all over the world** (all others). Search, categories and view are parts of the address and work without script.

Each app has one key: a running job **Progress**; not installed **Install** (none when the docker app blocks it); installed and not linked **Connect** (family apps only, `StoreRules.Connectable`); a higher version in the store than runs **Update** (never a system app); **Open**; else **Repair**. Install and Connect start at once from the list; an app with a strong right or access to Docker leads to its page first.

**`/store/installed`** lists every installed app, updates first: an update runs in its row with its steps, "Update all" rolls them out one after another (one confirmation; the waiting ones are kept in memory and a restart drops them), each row has Open and a "⋮" with Repair and Uninstall (not for a system app). The list follows the store's live channel.

**The app's page** has the banner (the other actions in its "⋮": Repair, Uninstall, Uninstall and delete data, each with its short question), the pictures, the description as text, "What's new", "Good to know", the history, Grant when rights are missing, and for an app that is not here the rights and **one question**: everywhere only behind the JulOS sign-in (`reach: internet`, `protected: true`; chosen), at home only (`home`), open on the internet (`internet`, not protected). The server takes the chosen one, or the safe default when nothing is sent (the owner may set "at home" as the default, never "open"). A job of the app shows its steps here (`/store/installs/<id>/timeline` while it runs); `/store/installs/<id>` redirects here.

**`/store/admin`** shows the sources, the default above, the connection to the docker app and the history; `/store/settings` redirects here. The sources come from the docker app's door (below): a key in the page's bar opens "Add a source" (`/store/admin/sources/new`, a dialog), each row has "Load again" as a key and, where the row is wide, "Show its apps" beside it (base RowKeys), with "Remove" in the "⋯" (`/store/admin/sources/{id}/remove`, asked once more when apps came from it). Without the door, or for a person the docker app refuses, the rows are the sources the list names, with no key. Letting other people install is not part of this.

### What the store reads beyond the contract (all optional)

Each is read on its own, bounded and cleaned, shown as text, and left out when missing or odd. Nothing is made up.

| Field of an entry of `GET /apps` | Form | Used for |
|---|---|---|
| `runningVersion` | text, 64 | Update key, "Good to know" |
| `category`, `homepage`, `screenshots`, `iconUrl` | as in the contract | filter, departments, pictures |
| `source` | text, 40 | the department's name |
| `sourceUrl` | https address | **not sent yet**: without it an app of a source is never in a source's own department |
| `labels` | `{"de"?,"en"?}`, 60 each | the name shown in that language (cards, rows, the app's page, dialogs, history); a language without one shows `label`; search finds both. Never used to recognise an app, and jobs and links keep `label` |
| `description`, `releaseNotes` | text or `{"de","en"}`, 2000 | the page, "What's new" (one line per line) |
| `features` | array of texts or `{"de","en"}`, 12 of 160 | the list with check marks |
| `addedAt`, `updatedAt` | `2026-12-31` or ISO 8601 | hero, "New" mark |

Today the docker app sends `category`, `homepage`, `screenshots` and `iconUrl` only for entries of a source.

**Linked** means a live link (a key, not revoked) that names the app: the one at the address of the newest store row, or one whose `app_id` (the id the app gave when it linked, SD-03) is the catalog id. An app linked by hand on the consent page is linked.

**Open** goes to: the origin of the live link, else the origin the owner confirmed at the last install or connect of the store (when no uninstall came after), else for the docker app its address in the settings, else the one origin of the desk (`AppOrigins`) whose first host label is the app's id. Never from a request; `ToolRules.OriginOf` keeps http and https only.

**Installed apps (decisions 142 and 149).** The page of an installed app that is not a system app offers **Repair** and **Uninstall**, one tap each: the buttons post to `/store/<app>/reinstall` and `/store/<app>/uninstall` and are the confirmation of the step themselves (`PostButton.Confirms`). Uninstall keeps the data; "Uninstall and delete data" stands apart with its own question (decision 143). Connect is only for a family app that no link names; a foreign app never shows it.

## The sources of apps (`/api/install/v1/sources`, docker app 0.2.1-dev.53, decision 156)

`GET /sources`, `POST /sources`, `POST /sources/{id}/fetch`, `DELETE /sources/{id}` (contract section 1). Besides the key, each of them names the person JulOS acts for in the header `X-JulOS-Person`; the docker app finds the person by the `sub` they sign in there with and asks for its right of the administrator.

**Which id.** The sign-in centre gives every app the same `sub` for a person: `person_sub.sub` (decision 8), written into the ID token (`TokenMint`), and a base app keeps it as `users.hub_sub`. So JulOS sends the `sub` of the signed-in person, read from `person_sub` by the id of their session, never anything of a request. A person without one has never signed in to any app and is answered like an unknown one.

`403` with `person_required`, `unknown_person` or `forbidden` keeps its code; any other `403` is about the key. A docker app without the door answers `404`: the administration shows the sources its list names and offers nothing. A fetch may take a minute and a half, so those two calls wait up to 100 seconds, the others 15.

## Why a job failed

`GET /installs/{id}` may carry `reason` `{"de","en"}` (docker app decision 240). JulOS reads each language through `StoreRules.ReasonText`: one line of plain text, control and invisible characters out, at most 200 characters; a text with something that looks like a secret (a password or token with its value, an address with credentials, a long key) is not shown at all. It is kept with a failed job (`store_installs.reason_de`, `reason_en`, migration 032), so the history still says it when the docker app has forgotten the job, and stands in place of JulOS's own sentence on the app's page and in the history. Only ever written as text. **Not under the failed key:** the base's line under a `JobKey` is a small popup for a word or two; a sentence runs off a phone's screen and is covered by the next row. It needs a part in base first.

## The contract with the docker app (`/api/install/v1`, docker app 0.2.1-dev.13)

`GET /apps`, per app: the fields of the install contract plus

- `leftover` (bool, absent = false): `installed: false` and a record is left. Read as true only when it is the JSON `true`. A store install replaces it.
- `hubScopes` (array of 0 to 8 strings, each `^[a-z]{2,20}$`, absent = none): the hub rights the app declares it needs. Read tolerantly (`DockerSession.HubScopes`): not an array or more than 8 items, none; an item of the wrong type or form is left out; a word twice counts once. Never a failure.
- `address` (optional string, docker app 0.2.1-dev.13): the `https` origin an installed stack with a route has (absent for no route, a leftover or an app that is not installed). Read tolerantly (`StoreRules.AddressHost`: https, a full host name, no port, path or user; a bare host name is accepted too); anything else is none and the next source counts.
- `summary`, `symbol`: as before.

`POST /installs` with `"connect": true` and the install fields (`app`, `host`, `reach`, `protected`, `hubLink {hub, code, inner}`) starts a job of kind `connect` with the steps `link`, `restart`, `address`. The job, its steps and the progress `GET /installs/{id}` are those of an install. A step may be `skipped` (state `4` or the word): it counts as done. Refusals: `invalid`, `invalid_link`, `protected` (docker-app, caddy, core), `not_found`, `not_installed` (also for a leftover), `install_busy`, `no_backup_dir`, each with a text in `err.store.*`; a connect is refused together with `replace`. JulOS checks `not_connectable`, `not_installed` and `already_linked` before it asks, so a refusal there makes no code and no row. `FakeDockerApp` in `tests/JulOS.Tests/Store/StoreHost.cs` follows this contract.

## The origin pitfall

An install code is bound to ONE origin. The docker app links an app at the stack's OWN address when it has one, else at the `host` JulOS sends. If the code was made for another origin than the one the app really signs in from, the code is burnt (the exchange is refused) and the job page shows "waiting for the app to start and link itself". So a tap on Connect takes the address in this order (`StoreRules.KnownHost`): the `address` of the stack (the docker app sends it for an installed stack with a route), the host of the last install or connect row here that succeeded (a failed or unfinished job's host is never reused), the one `https` origin of the desk that fits the app's id; only when none is known the proposal. The page of the app lets the owner type the right one. A live link at the stack's own address that the store did not make (an app linked by hand before) is replaced by the tap; at any other address it needs the tick (decision 120).

### No invented name, and a link at the wrong address (15 Dec)

- **Connect never invents a "-2" name.** When no address is known (not the docker app's `address`, not the last row here, not a desk origin) the tap sends `host` = `<app id>.<domain>`, the plain name under the store's domain (`StoreRules.PlainHost`: the proposal's `domain`, else what stands after the first label of its host), never the deduped proposal (`ai-2`). The docker app uses a `host` as it is: it repoints a dead route or a route of the same app, and when Caddy refuses it the job ends `failed` with `host_taken`. A known address is sent as it is (the docker app answers `invalid` for another host of a stack that has one). Install keeps the proposal.
- **Linked at the right place.** When the docker app says where the stack runs (`address`), only a live link AT that origin counts as linked (`StoreRules.LinkedAtStack`). An app linked at `ai-2` whose stack now answers at `ai` shows **Connect** again, and Connect is not refused with `already_linked`. When the new link is granted, every older live link of the same app id at another origin ends (`LinkHooks`, store codes only): the same end as an uninstall's (the sign-in client is blocked, its sessions end, the yes for chats and the entry at the AI app go), one history line `connect.revoke ... replaced by the store's link at <origin>`. For the AI app the code carries `aihost`, so `tools.ai_origin` moves to the new origin in the same transaction.
- **Uninstall that leaves data (`data_left`, docker app 0.2.1-dev.15):** the app is gone, its data stayed, and the job names it in `kept`. It counts as a successful uninstall (the links are taken back as for `ok`). `kept` is read tolerantly (`StoreRules.KeptOf`: not a list is none; an item that is not a text or is empty is left out; at most 20 items of at most 100 characters, control characters removed), kept in `store_installs.kept` (migration 019) and shown on the job page as text, never as markup: "The app is removed; this data stayed: ...".
- **Move a link with one tap (decision 140).** An app linked at an address that only redirects to the app's own domain is not moved by the tile (the stack's `address` says nothing about it). `/store/<app>/connect` of a linked app shows the notice and the connect form with an EMPTY address field: a typed address whose origin no live link of the app sits at starts a normal connect there (`StoreRules.MovesLink`; install code, link, restart, address). The same address, or none, stays `already_linked`. Own addresses, base too old, foreign, not installed and a running job are refused as before. The old link is not touched by the store's start; the new link's grant ends it (see above) and Diagnose shows it as "Replaced" with Remove.
- New codes of the docker app with words (`err.store.*`, and `store.failed.*` for a job): `host_taken`, `link_no_place` ("The app's data folder was not found."). The steps of a connect may run in any order (`address`, `link`, `restart`); no text assumes one.

### Connect asks the running app (base decision 772)

A Connect reads the app's own `GET {origin}/api/about` at the origin the link will have (`AboutClient.ConnectAsync`: the bounded, guarded read of the desktop, 5 seconds, 64 kB, no redirect, never loopback or link-local) and takes the `connect {back, roles, scopes}` block:

- `roles` become `signin_roles` of the code (1 to 8 distinct role keys); without a block: `admin,member` as before.
- `scopes` are added to what the catalog declares (`hubScopes`), then cut as always (`RightsFor`, `Cap`). **A strong right (agent, hosts, vault, aihost) from the about is NOT taken** unless the catalog declares it too (`StoreRules.DeclaredFor`): the tile shows the owner the catalog's list before his one tap, and an app that runs must not widen it by what it says about itself.
- `back` is checked (a path of the app itself) but **not** used as the sign-in address: it is the way back of the app's connect page (`/connect/back`), while the sign-in client needs the callback every base app has (`/api/auth/hub/callback`, `HubPaths.Callback`); the install exchange of the base also fixes the stored return address of a link to the origin. So a later reconnect through the app's own page may still ask the person's tick for a changed return address.
- No answer, a status other than 200, a body too large or not JSON, no `connect`, or any wrong part of it (all or nothing): the values of the catalog, as before. Install reads nothing (the app does not exist yet).

## The rights rule

What an install or a connect gives is `StoreRules.RightsFor(app, aiOn, declared)`, in this order:

1. `signin`, `tools`, `notify`, `report` always (`report` is the plain right of the error door, see the end of this page); `ai` when the AI app is connected (the code asks for an entry there, which fails otherwise).
2. The AI app (catalog id `ai`) gets `aihost` instead of `ai` (decision 113: it is the AI app, it gets no entry at itself).
3. What the app declares (`hubScopes`), added after those, cut to what `LinkRules.Cap(..., byStore: true)` offers a store code: `ai`, `signin`, `tools`, `notify`, `report`, `vault`, `hosts`, `agent`, `google`; an unknown word is dropped. `aihost` is kept only for the app `ai`; `ai` is dropped when no AI app is connected and for the AI app itself.

The tile shows the rights as a line of words (without `ai`: the tile does not ask whether the AI app is connected, to keep the page's budget). The app's page lists them in plain words (the texts of the consent page, `connect.scope.*`) before its form, a strong one (`agent`, `hosts`, `vault`, `aihost`, `google`, `StoreRules.IsStrong`) with a warn badge. The row keeps exactly the rights the code carried (`store_installs.rights`) and the job page lists them. The list and the install code come from the one function, so nothing can promise what the code does not carry. A right outside `LinkRules.Offered` and `StoreOnly` can never reach a code.

A connect code behaves like an install code of the store (`by_store`): with the right `aihost` it makes the app THE AI app in the transaction of its link (`LinkHooks`, decision 113), and the sign-in client, the entry at the AI app and the link are made by the same hooks.

## What was not checked

Against the real docker app (0.2.1-dev.12): the stand-in follows the contract as written to JulOS; the restart of a real app after Connect and its first link with the code were not run, and neither was a connect for an app whose stack address differs from the store's row.

## The door of the docker app's MCP tools (decision 119)

Own door `/api/store/v1` (SEC-07: no cookie, no Origin, body at most 2 KB), `Data/Store/StorePaths.cs`, `Service/Store/StoreDoors.cs` (raw door) and `DoorCodes.cs` (the services `IssueDoorCode`, `ReadLinkState`). The bearer is the connect key of a **live link that holds the right `install`** and whose address is the setting `store.dockerapp_origin` at that moment (checked again inside the service); anything else is `401 unauthorized`. Wrong keys are counted by the base. The right `install` is offered to that address alone (`LinkRules.InstallAllowed`): the consent page shows it with a strong text, and a grant at any other address is undone (no key); a code with it for another address is refused at the exchange; the store's codes never carry it.

| | |
|---|---|
| `POST /api/store/v1/link-code` | body `{"app": "<catalog id>", "origin": "https://<host>", "label": "<name>"?}`; answer `200 {"hub", "code", "inner", "pending": [...]}` (`inner` null when the setting `store.hub_inner` is not set) |
| `GET /api/store/v1/link-state?origin=https://<host>` | answer `{"linked": bool, "app": "<id>"\|null, "scopes": [...]}`; an origin JulOS does not know, or whose key ended, is `linked: false` |

**Errors** (`{"error":{"code","message"}}`): `401 unauthorized`, `413 request_too_large`, `400 bad_request` (no object, no app id, a label that is no name), `400 bad_origin` (not an https origin with a full host name, no port, path or user), `404 not_in_catalog` (docker app's catalog has no such app, or an app JulOS never links in place: julos, docker-app, caddy), `409 own_origin` (JulOS's, the AI app's, the site's or the docker app's address), `409 not_stack_address` (the catalog has no `address` for the app, or it is not the address asked for: a code is made only for the address the app's stack runs at, decision 123), `409 taken_origin` (a live link is there; only a link that THIS key installed for the SAME app is renewed, with a code that says `replace`), `409`/`503 install_off` (the centre has no address, or the docker app's catalog cannot be read), `429 too_many` (30 calls an hour per key, or too many open codes).

**The rights rule with pending.** The code carries `StoreRules.DoorRights(...).Granted`: the plain rights of `RightsFor` (sign-in, tools, notices, `ai` when the AI app is connected). The strong ones (`IsStrong`: agent, hosts, vault, and `aihost` for the app `ai`) are NOT in the code; they are answered as `pending`. They come only with the owner's tap: on the tile of the linked app **"Not given yet: ... [Grant]"** (`StoreRules.Missing`, `GrantRights`, page `/store/<app>/grant`): the declared strong rights the live link does not hold are added to it (`ConnectStore.WidenAsync` of the base; same key, no reconnect), one history line `store.grant`; for the AI app `aihost` also sets `tools.ai_origin`. The AI app's own address is `own_origin` at this door (its code has no `aihost`, so it is no exception). The code is the store's kind (`by_store`, issued by the key, 30 minutes, once; a newer code for the address takes the older's place). History: one line `store.door.code` per call that passed the shape checks (key, app, address, rights, pending or the refusal), never the code.

**A planted link never gets a strong right (review M1).** The Grant tile and `GrantRights` count only a link the STORE made (`by_store`) at the address the app's stack runs at (the docker app's `address`); with no stack address there is no Grant and the tap is refused with `no_stack_address`. The door makes a code only for the stack address of that app and refuses every other address and a catalog without an address as `not_stack_address` (decision 123; it replaces the old `app_linked_elsewhere` refusal). The widening is the base's `ConnectStore.WidenAsync` (base decision 776), called inside `GrantRights`'s transaction: JulOS never writes `connected_apps`. JulOS registers `IDeclaredScopes` (`DeclaredScopesFromCatalog`: the strong rights the catalog declares for the app whose store-made link is at that address and whose stack runs there; else none), so the base's own `WidenConnect` adds nothing else either.

**The system apps Caddy and the docker app (decision 138).** They are linked on the consent page and never in place, so their link lacks what they declare (the plain right `tools` above all). For these two (`StoreRules.IsGrantSystem`; not JulOS) the tile offers the same Grant tap while something is missing, and `GrantRights` accepts their live link at the stack address of the catalog even when the store did not make it (for the docker app also the link at `store.dockerapp_origin` when the catalog has no address for it). The tap gives `RightsFor` minus the link's rights: the plain ones, and a strong one only when the catalog declares it. A link at another address is `not_linked`; every other app keeps the `by_store` rule. Two fallbacks for the live install: the docker app may be missing from the catalog altogether (no tile; its grant is at `/store/docker-app/grant`, with the link at `store.dockerapp_origin`), and Caddy with no address in its entry uses the one live link of the app `caddy` whose host's first label is `caddy` (`StoreRules.OriginFor`, only when exactly one), tile and tap alike.

**link-state says only what the docker app made (review M2).** It answers `linked: true` with the app and its rights only for a link of the store that a key at the docker app's address installed (its own code); every other address (unknown, ended, made by someone else) is `{linked:false, app:null, scopes:[]}`. At most 120 calls an hour per key (`too_many`), one history line `store.door.state` per call. The count of both limits runs under an advisory lock of the key (`pg_advisory_xact_lock`), so calls in parallel cannot pass it together. (The base's door also refuses with 401 when more than 16 checks of one bucket run at once.)

**Not checked:** against the real docker app and its MCP tools; the consent page was shown only by its text, not looked at in a browser.

### A minimum base (decision 125)

JulOS names the oldest base it links: `LinkRules.MinBaseVersion` (2.0.1-dev.38, the first that re-links by `install.json`). `AboutClient.BaseVersionAsync` reads `baseVersion` of the app's about (the same bounded, guarded read as the others); `BaseVersions.TooOld` judges it.

- **Connect** (the app runs): a version below the minimum, or a version field that does not parse, is refused before any code is made, with `err.store.base_too_old`: "This app is too old for JulOS. Update it first (it needs base 2.0.1-dev.38 or newer)." No row, no code, the docker app is not asked.
- **Install** (a fresh app): its about is not read by the store; the app is not running yet. At its first start the install exchange reads the about of the origin and refuses with `base_too_old` when it is too old; an about that does not answer lets it through.
- **Consent page**: the exchange reads the about of the app's origin the same way. A too-old app gets `server_error` (the base's hook can only throw), nothing is linked and the code stays unused.
- An about that cannot be read, or has no version field, never blocks.


## Foreign apps: the sign-in client and the messages (decision 129)

A **foreign app** is an app of another platform that the docker app installs from its catalog: it has no base code and no connect key, so it is not linked by `link-code`. The docker app's catalog marks it `foreign: true` (read only as the JSON `true`, `DockerApp.Foreign`); the same door as above makes its standard sign-in client (`docs/OIDC-CLIENTS.md`), so the admin installs once and signing in works at the app's first start.

### `POST /api/store/v1/oidc-client` (register)

The same key and check as `link-code` (a live link with `install` at `store.dockerapp_origin`; anything else is `401 unauthorized`), body at most 2 KB, at most 30 calls an hour per key (`too_many`, counted under a lock of the key like the other limits), one history line `store.door.client` per call that passed the key check (key, app, origin, outcome; never a secret, and nothing of a wrong body: `app=-`), so a wrong body or a wrong app counts toward the limit too (the limit is checked right after the key, before the shape). The catalog of the docker app is read by the door BEFORE the service takes the lock of the key and its transaction, so a slow docker app holds neither.

| | |
|---|---|
| Body | `{"app": "<catalog id>", "origin": "https://<host>", "callback"?, "signedOut"?, "backchannel"?, "rotate"?}` |
| Paths | relative, start with one slash, no query; absent is `/signin-oidc`, `/signout-callback-oidc`, `/backchannel-logout`; `""` is none (a callback cannot be none: `bad_request`); a value that is no text is `bad_request` |
| `rotate` | only the JSON `true`, only for a client that exists: a new secret and a new notify token, both answered once. It is also the only way to move the app to another origin: a repeat call with another origin and no `rotate` is `409 origin_changed`; with `rotate` the origin changes, the people's sessions, access tokens and refresh tokens of the old address end (logout queued) |
| Answer `200` | `{"authority", "internalUrl", "clientId", "clientSecret", "notifyUrl", "notifyToken"}` |

`authority` is the issuer (the sign-in centre's address), `internalUrl` the setting `store.hub_inner` (null when not set), `clientId` the app id (2 to 40 characters of lowercase letters, digits and dashes, never the shape of a made client id), `notifyUrl` the issuer's address plus `/api/apps/notify/v1/foreign`. **`clientSecret` and `notifyToken` are in the first answer only**: a repeat call for the same app (the origin and the paths may change) answers `null` for both and the docker app keeps what it stored. Only hashes are stored.

**Errors** (`{"error":{"code","message"}}`): `401 unauthorized`, `413 request_too_large`, `400 bad_request` (no object, a wrong app id, a wrong path), `400 bad_origin` (not an https origin with a full host name and no port, path or user; or not a host under the same parent as the docker app's host, the stack's own address rule: `<name>.<parent>`, `StoreRules.UnderParent`; the parent is the docker host minus exactly one label and keeps at least two, and is no registry suffix such as `co.uk`; a one-label parent only for `local`, `lan`, `test`, `internal`), `404 not_in_catalog`, `409 not_foreign` (the catalog entry has no `foreign: true`: a base app is linked by `link-code`), `409 own_origin` (JulOS's, the AI app's, the site's or the docker app's), `409 taken_origin` (a live link, another foreign app, or a sign-in address of any other client is at that origin), `409 origin_changed` (the app has another origin already; send `rotate`), `409 taken_app` (a client with that id exists that this door did not make, or its name is in use), `409`/`503 install_off` (the centre has no address, or the catalog cannot be read), `429 too_many`. The catalog is read by JulOS itself, as for `link-code`; no address of the stack is needed (the app is not installed yet at its first call).

### `DELETE /api/store/v1/oidc-client?app=<id>` (remove)

The same check and limit. Removes the client this door made (`StandardClients.RemoveAsync`: its people's sessions, access and refresh tokens and queued logouts go with it, the notify token too) and answers `200 {"removed": true}`; a repeat call, an app that has no such client or a client of another kind answers `{"removed": false}` and touches nothing (idempotent). No catalog is read. No `app` or a wrong one is `400 bad_request`.

### The roles

A new client has the roles `admin` and `user`; the owner of the centre holds the first without a row (decision 124). `ForeignRolesWorker` (every 10 minutes, the first round 30 seconds after the start) reads each foreign client's own `GET <origin>/api` with the guarded read of the about (`AboutClient.DeclaredRolesAsync`: 5 seconds, 64 kB, no redirect, never loopback or link-local, the name checked after it is resolved) and, when the answer is an object with a `roles` list (1 to 12 distinct role keys; each a text, or an object with a text `key`; all or nothing; the order is the app's for the new ones), APPENDS the ones the client does not have yet at the end of its roles (at most 12 in all). Roles are only added: nothing is removed or reordered, so the first role (the owner's) stays, nobody loses a role or a session, and the registration default role is pinned to what it was, so a new role never becomes the one people get by themselves. Taking a role away or changing the order is the owner's job in the centre. No answer, a status other than 200, no list or a wrong one: the roles stay as they are (the defaults, or the last list read).

### The messages: `POST /api/apps/notify/v1/foreign`

Under the notify door of the apps of the family (`/api/apps/notify`), but its bearer is the **notify token** of the client (`ForeignNotifyCheck`: SHA-256 hash lookup, valid only while the client's secret is the one the token was made with, so a new secret from anywhere makes it worthless; wrong tokens are counted per address like wrong keys). Body at most 8 KB: `{"title" (1 to 200), "text"? (0 to 2000), "severity"? (info, success, warning, error), "link"?, "key"?, "audience" (admins, everyone, person), "to"? }`. Answer `202 {"results":[{"person","delivered"}], "dropped"?}`.

| Audience | Who |
|---|---|
| `admins` | the people who hold the client's first role (the owner of the centre too) |
| `everyone` | everybody who holds a role the client still offers (the owner too), every holder, up to a hard cap of 500 people per message (logged when it is hit); the delivery limits of every app stay (20 messages an hour for the client, 5 an hour for a person) |
| `person` | `to` (the person's sub at JulOS, a Guid) only when they hold a role; else `dropped: no_recipient`, the same answer as for a sub nobody has |

`link` is a path of the app (`/pages/7`) or an https address on the client's OWN origin (shown as origin + path); any other origin, a user in the address, another port or a path with a space is `400 bad_link`. The delivery is `NoticeDelivery`'s: 20 messages an hour for the client, 5 an hour for a person, a `key` seen for the same audience in the last 30 minutes is `dropped: duplicate`, one history line per person without text, the title begins with the app's name. The bell holds 120 characters of title and 300 of text: what does not fit is cut with an ellipsis, never refused. The severity is the bell's level (success is `ok`, warning `warn`, error `danger`). Errors: `401` (no or wrong token), `400 bad_title`, `bad_text`, `bad_severity`, `bad_key`, `bad_audience`, `bad_link`, `bad_request`, `403 app_disabled` (the client is blocked), `429 rate_limited`.

### On the store's pages

An entry with `foreign: true` stands in a source's department or in "From all over the world" (decision 149), and its page says: "This app is not from the app family." (a second line, "This app gets access to Docker", shows only when the entry has `dockerAccess: true`, decision 143; it said "and gets access to Docker" before decision 142: the catalog has no field for the Docker socket, so the half sentence is gone) ("Diese App kommt nicht aus der App-Familie."). The Install tap of the store only starts the install for such an app: it makes NO install code (`POST /installs` carries no `hubLink`), the app's page shows no card of the family's rights, and a connect is refused (`not_connectable`); the docker app registers the app's sign-in client itself through this door. The history line of the install says `foreign` and has no rights.

**A foreign app with no web page (decision 141).** When the docker app answers `GET /proposal/{id}` with `409 no_page` for a foreign entry, the install page shows the foreign notice and "This app has no web page; it is installed without an address." ("Diese App hat keine Webseite; sie wird ohne Adresse installiert."), no address, reach or protection field and one Install button. Its post (`nopage=1`) asks no proposal and needs no origin: `POST /installs` goes with no `host` and no `hubLink` (the docker app refuses a `hubLink` for a foreign entry), no install code is made, the `store_installs` row has no host and no origin, and the progress page has no "Open" without an address. The tile's tap asks the proposal once and takes the same way on `no_page`. A family entry with `no_page` stays an error ("The docker app cannot propose an address for this app", code `no_page`): its link needs an address.

**Images, facts and "uninstall and delete data" (decision 143).** The docker app's list carries, per entry and only when there is something: `iconUrl` (`/api/install/v1/apps/{id}/icon`), `screenshots` (`[{ "url": "/api/install/v1/apps/{id}/screenshots/{n}", "caption"? }]`, at most 6), `category`, `homepage` (https only), `path` (starts with "/") and `dockerAccess` (the app mounts the Docker socket). The image doors take the same Bearer key (scope `install`) and serve png, webp or jpeg of at most 256 KB with an ETag (`If-None-Match` gives 304; 404 when there is none). JulOS never hands those addresses to the browser: `/store/media/<app>/icon` and `/store/media/<app>/screenshots/<n>` (owner of the centre) fetch the door with JulOS's key, check the first bytes and the size again, and serve the bytes from JulOS's own origin with `nosniff`, `default-src 'none'; sandbox`, a private cache and an ETag (a small memory cache, 64 images and 4 MB). Any failure is a 404. `POST /api/install/v1/uninstalls` takes `{ "app", "deleteData"? }`: JulOS sends `"deleteData": true` only from the question of `/store/<app>/uninstall-data` (its text says the data goes and the docker app keeps a copy for 7 days); the plain Uninstall sends `{ "app" }` only. "Gets access to Docker" shows only when `dockerAccess` is `true`.

**Not checked:** against the real docker app and a real foreign app; the pages were tested by their text and not looked at in a browser; the notify token and the secret were not checked with a stock client library of another platform (the sign-in itself is tested with the centre's own test client).

## The right `report` and the error door (decision 133)

The apps of the family (base 784) send JulOS their own error reports. The data and the services are built; the page that shows them (the diagnose page) comes later.

### The right

`report` is a **plain** right, like `notify`: `LinkRules.Report`, in `LinkRules.Scopes` (so a consent or a connect that wants it succeeds), in `LinkRules.Offered` (so an install code can carry it) and in `StoreRules.RightsFor` (so every store code and the docker app's door code carry it, never as `pending`). It is **never owner-only** (`LinkRules.OwnerOnly`: another administrator may give it) and never strong. The apps add `report` to the `want` of every hub connect with no tick of their own; JulOS adds it to every code without a tick too: the owner's page `/centre/install` has no box for it (`LinkRules.WithReport`), `IssueStartCode` names it for every app, and the tile and the job page list it as "Error reports". The consent page of the base shows every wanted right as a box that is ticked already (that page is the base's, JulOS does not change it). A link made before without `report` stays valid for everything else; only the error door answers it `401`. Text: `connect.scope.report`, `store.right.report`.

### `POST /api/apps/errors`

Own door (SEC-07: no cookie, no Origin), `Data/Errors/ErrorPaths.cs`, `Service/Errors/ErrorDoors.cs` (raw door), `TakeAppErrors.cs` (the service), `Logic/Errors/ErrorRules.cs` (the pure checks) and `ErrorStore.cs` (the SQL, every statement names `app_id`). The bearer is the connect key of a **live link that holds `report`**; anything else is `401 unauthorized` (wrong keys are counted by the base). The body is at most **64 KB** (`413 request_too_large`).

Body: `{"reports":[{"kind","type","fingerprint","frames","path","status","source","appVersion","baseVersion","firstTime","time","count"}]}`. Unknown fields are ignored and never stored. At most **50 reports** are looked at per call; the rest are dropped and counted. A report that is wrong in ANY field is **dropped alone and counted**, the others are kept. The answer is **`202 {"taken": n, "dropped": n}`** (any 2xx takes them; the apps retry 5xx and 429). A body that is no JSON object with a list `reports` is `400 bad_request`. At most **120 calls an hour for one link** (`429 rate_limited` with `Retry-After`, counted in memory for every call that passed the key; the per-link count is the id of the link, no address).

| Field | Rule |
|---|---|
| `kind` | `exception` or `status` |
| `type` | a .NET type-name shape `^[A-Za-z_][A-Za-z0-9_.+`\[\],<>]*$`, 1 to 200 characters (`http.404` fits) |
| `fingerprint` | 16 lowercase hex characters (`^[0-9a-f]{16}$`) |
| `frames` | a list of at most 20 texts, each 1 to 300 characters of ``^[A-Za-z0-9_.`<>+,\[\]-]+:[0-9]+$`` (`Namespace.Type.Method:line`; no path, no space); may be empty |
| `path` | null, or 1 to 200 characters that start with `/`, no `?` and no `#` |
| `status` | null, or an integer 100 to 599 |
| `source` | null, or the same type-name shape as `type` |
| `appVersion`, `baseVersion` | `^[0-9A-Za-z.+-]{1,50}$` |
| `firstTime`, `time` | ISO 8601; a time outside [now minus 30 days, now] is taken as the nearest end of it; `firstTime` after `time` is moved to `time` |
| `count` | an integer 1 to 1,000,000 |

### What is stored

Migration `023_app_errors.sql`: `app_errors (app_id, fingerprint, kind, type, path, status, source, frames text[], app_version, base_version, first_seen, last_seen, count bigint, primary key (app_id, fingerprint))`, `app_id` the id of the app's link (`connected_apps`, deleted with it). **Nothing else**: no address, no person, no key, no message text. A report of a known group **adds its count**, keeps `first_seen`, moves `last_seen` and takes the versions and the frames of the newest report; two reports of one group in one call are one. **At most 500 groups per app**: after a call the groups with the oldest `last_seen` beyond the 500th are deleted (the calls of one app wait for each other under an advisory lock, so none passes the cap together). **Retention:** a daily sweep (`SweepAppErrors`, `Workers/Errors/ErrorSweepWorker`, the first round five minutes after the start) deletes the groups not seen for 30 days. The minute worker of the approvals was not reused: a daily job does not belong on a minute timer.

### The services of the owner (no page yet)

`ReadAppErrors` (`AppErrorsAsk(appId, page)`: the groups of one app, newest `last_seen` first, 25 to a page, with the total) and `ClearAppErrors` (`AppErrorsClear(appId, fingerprint?)`: one group, or all of the app's; the history line `errors.clear` names the app, the group or "all" and the number, never a report). Both are for the **owner of the centre alone** (decision 18; another administrator gets `hub.owner_only`, a member is refused by the permission `julos.centre`). A missing app is `errors.app_missing`, a fingerprint of a wrong form `errors.bad_fingerprint`.

**Not checked:** against a real app of base 784 (its sender was not there when this was built); the consent page with `report` among the boxes was not looked at in a browser; the backup and restore of the new table is covered by the generic dump, not by a test of its own.

## The right `google` and the one Google client (decisions 144 and 145)

The owner sets up ONE Google OAuth client for the web in JulOS, once. Every linked app that holds the hub right `google` may fetch it from JulOS and use it when it has no client of its own. Every app stays usable alone: without the right, or without a client set, the door says so and the app uses its own.

### The right

`google` is a **strong** right (`LinkRules.Google`; `StoreRules.IsStrong` includes it): it hands out a secret. It is in `LinkRules.Scopes` (the consent page lists it with `connect.scope.google`), in `LinkRules.Offered` (the owner's page `/centre/install` has a box `scope_google`, `link.scope.google`) and in `LinkRules.OwnerOnly` (another administrator cannot give it at the consent). An app declares it in its `hubScopes`; **a code of the docker app's door never carries it**: `StoreRules.DoorRights` answers it as `pending`, and the owner's tap **Grant** in the store adds it to the live link at the stack's own address (`StoreRules.Missing`, decisions 119 and 138); the key stays. The tile and the page show it as "Google client" with the warn badge (`store.right.google`).

### `GET /api/apps/v1/google-client`

Own door (SEC-07: no cookie, no Origin), `Data/Google/GooglePaths.cs`, `Service/Google/GoogleDoors.cs` (the raw door) and `GoogleServices.cs` (`ReadGoogleForApp`). The bearer is the connect key of a **live link that holds `google`**:

| Answer | When |
|---|---|
| `401 unauthorized` | no key, a wrong one, a revoked one (wrong keys are counted and limited by the base) |
| `403 forbidden` | a live key that does not hold `google` (the guard knows only "no", so the check lets such a key pass and the handler says 403; the lookup is itself limited to 30 an address a minute) |
| `404 not_set` | the right is held and no client is stored |
| `429 rate_limited` + `Retry-After: 60` | more than **30 answers an hour for one link** (in memory, `Hits`, as the error door; a call that does not pass the key or lacks the right does not count) |
| `200 {"clientId","clientSecret","version"}` | the client |

Every answer has `Cache-Control: no-store`; errors have the form `{"error":{"code","message"}}`. **One line of the history per answered call** (200 and 404, not 401, 403, 429): event `google.client`, the app's name as the actor, detail `app=<origin> version=<n|none>`. The secret is never in a log, a history line, a text of an error or a model's `ToString`; it is written into the one response that holds it. The app should keep the client by `version` and ask again when its own use fails.

### `POST /api/apps/v1/google-return`

The start of a connect with JulOS's client (decision 145, base `CONTRACT.md`, "One return address for the hub's Google client"). Own door, checked exactly as the one above (`401`, `403`). Body of exactly two fields, `{"origin":"https://notes.example.com","state":"<64 lower-case hex: SHA-256 of the state>"}`; the answer is `200 {"redirectUri":"https://<julos>/outside/google/callback","expiresIn":600}` with `Cache-Control: no-store`.

| Answer | When |
|---|---|
| `400 invalid` | the body is not those two fields in that shape |
| `404 not_set` | JulOS has no Google client |
| `503 unavailable` | JulOS has no public address (the setting of the centre's address); it is never taken from the request |
| `409 origin` | `origin` is not the registered origin of THIS link (or that origin is plain http on another machine) |
| `409 state` | the hash is registered already |
| `429` | over 60 starts an hour for this link, with `Retry-After` |

### `GET /outside/google/callback`

The ONE return address entered at Google. Public, no session; it sets and reads no cookie (the request's cookies are dropped before anything looks at them). It reads exactly one `state` (43 characters base64url) and exactly one `code` (at most 2048 characters) or `error`; anything doubled, missing, both or of another shape is the plain error page (`400`). The row is taken by the SHA-256 of the state in the same statement that finds it (`delete … returning`, not expired); then the link must still be alive, hold `google` and be at the origin of the row. The answer is `303` to `<registered origin>/outside/google/callback` with only `state` and `code`, or `state` and `error=denied` (whatever Google said). The target comes from the row alone, never from the request (query, `Host`, `Referer`, forwarded headers). `https` only, `http` for this machine only. `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, at most 30 calls a minute per address (`429`). The app keeps the state, the PKCE verifier and the exchange; JulOS never exchanges and never keeps a code.

**Logs:** JulOS writes no line with the query, the code or the state: the web server's request log is off (the base filters `Microsoft.AspNetCore` to warnings), the error boundary names the route alone, and nothing here writes a history line (a test captures every log line). A **reverse proxy** in front of JulOS that writes an access log does write the request line with its query, and its answer's `Location`; JulOS cannot stop that. A code seen there is worth nothing without the app's verifier, and the state is used up.

### Ending the whole access: `/settings/google/disconnect` (decision 146)

An entry in the personal part of the settings leads there ("Google trennen", shown only while a client is stored and a linked app holds `google`; the page itself stays reachable), for every signed-in person and only about themselves. The visit sends `status` to every linked app with `google`, side by side, 5 s each (15 s for `revoke`), and names each: loses Google, not connected, not reached. One button (the one confirmation, `EndGoogleGrant`) sends `revoke` to all of them and shows each result: disconnected (`revoked: true`), nothing to disconnect or Google has not answered yet (`false`; the app keeps trying), not reached. One history line, `google.ended`.

**The order:** `POST {origin of the link}/api/auth/hub/google-grant`, form field `token`, a JWT signed with the key and algorithm of the app's logout token, header `typ` = `google-grant+jwt`, claims `iss`, `aud` (the app's sign-in client id), `iat`, `exp` (two minutes after `iat`), `jti` (new for every call), `sub` (the person as the apps know them), `action` (`status` or `revoke`), and no other. It goes only to the registered origin, under the network policy of the logout token (a local network only with the app's tick "on the local network"), follows no redirect and reads at most 4 KB. Anything but `200` with the one boolean is "not reached". JulOS's own sign-out door refuses such a token as a hint.

**A deleted person:** before the base removes them (`IPersonDeleting.VetoAsync`, which this hook never uses to refuse) JulOS sends the same `revoke` to every linked app with `google`. What an app does not take is queued with only the person's id at the apps and the link (`google_revokes`), tried again by `GoogleRevokeWorker` for 24 hours and then dropped; a link that ended or lost the right is dropped at once. The same worker sweeps old starts of `google_returns`.

### Where the client is stored

Base 2.0.1-dev.66 (the copy here) has `outside_clients` (id and sealed secret) but no `redirect_uris` (base migration 034 came after, in an untagged dev) and JulOS names no outside provider, so base's settings page `/settings/outside` does not exist here. JulOS therefore has its own table, **migration `026_google_client.sql`**: `google_client (id, client_id, secret_sealed bytea, redirect_uris text[], version, updated_at)`, at most one row. The secret is sealed by the base's `SecretBox` bound to the row's id (`GoogleStore`; the place is in `SealedColumns`, so a restore opens it with the key that applies). **When JulOS takes a base with migration 034 and wants the one store**, `google_client` moves into `outside_clients` for the provider `google` in one migration; nothing else changes (the door and the page read through `GoogleStore`).

### The owner's page `/settings/google`

A settings area of the owner of the centre (the area "Google", group Administration; anybody else gets a 403), one page in three states (decision 157).

- **No client yet:** five numbered cards (project; the interfaces for calendar, tasks and health; consent screen; a web client with JulOS's ONE return address to copy; drop the downloaded file). The file is dropped or chosen (at most 6000 characters) and never pasted; a wrong one says why (empty, not JSON, a desktop client, no id or secret, too large, anything else). Typing id, secret and addresses by hand is folded away, closed. The secret is write-only: no field writes it back.
- **A client is stored:** one green line that says what is next, or, when the client does not list JulOS's address, one amber card instead with the address to copy, "Open at Google" and the file drop open, then "Your apps": every installed app whose catalog entry says `google` under `hubScopes` shows "Uses Google", the key "Allow" or, when the store has no link at its stack address, stands in one quiet line that leads to its store page. With several missing: "Allow all". With all granted the line says "All set" and each has "Open". Linked apps that hold the right and are not in that list (or all of them while the docker app does not answer) are shown as using it.
- **Changing and removing** the client are in a closed fold at the end, with the shortened client id and the date; removing asks first in a dialog (`/settings/google/remove`, it names the apps that use Google); saving and removing are dangerous steps (AUTH-15, the press or the chosen file confirms). The version grows by one when the id or the secret changes. History: `google.saved` and `google.removed`.

The tap "Grant" (`GrantRights` with `GrantInput.Only = google`; here, and only here, a consent link counts too when it is the app's one live link at exactly the address the catalog names for its stack, decision 160) gives the right `google` and no other, even when the app declares more; an app that does not declare it is refused (`store.not_declared`), each app has its own transaction and history line `store.grant`, a failure is said at that app. The store's card, row and app page name a single missing right ("Allow Google"). No tap leads to the consent page.

**Not checked:** against a real app that fetches the client; at Google itself (no real client was made).

## The updates door and the store

A linked app with the strong right `updates` (the owner alone gives it; a store code never carries it) reads and starts the waiting updates: [UPDATES-DOOR.md](UPDATES-DOOR.md) has the whole contract. What touches the store:

- A start of a store app asks `GET /apps` first and sends `POST /installs` with `replace: true` only when the catalog's `version` is the one the list names and higher than `runningVersion`; else the start is refused as `changed`.
- The job of that order is also kept as a reinstall of the store (`store_installs`), so `/store/installs/{id}` shows it and leads to the docker app's question when it asks one (`state: asks` and `answerUrl` at the door).
- An order whose answer never came (time out, a broken connection, an unreadable answer) is not undone: the job stays and is settled by the `runningVersion` the docker app reports.
