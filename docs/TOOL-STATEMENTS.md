# Hub statements for app tools, and the approval of writes

Status: **built on the branch `claude/tool-statements`, JulOS side only** (2026-12-02); the pages for the person (sheet, list, levels, trust switch, push text, bell rows) are built from the owner's approved design "KI-Anfragen (JulOS)" (2026-12-03, part 12). The ai app's side (connect to apps, ask for statements, wait for approvals) is a separate build. Plan and owner decisions of 2026-12-02 are merged below; where they differ from the first plan the decision wins.

Names used here are placeholders: `hub.example.com` (JulOS), `ai.example.com` (the AI app), `notes.example.com` (an app with tools).

## 1 What it is

An agent (Claude Code, the AI app's own assistant) calls a tool of an app (a to-do list) through the AI app. The app does not trust the AI app to say who is calling or whether a person agreed. **JulOS signs one short statement per call** with the sign-in centre's key, and the app checks it:

- **who:** the person (`sub`), and which client of the AI app (`cli`);
- **what:** the tool and the fingerprint of the arguments (`args`), computed by JulOS itself;
- **how it claims its right:** `mode` is `read`, `approved` or `freed`. JulOS picks it from its own records, **never from what the AI app says**;
- **for whom:** `aud` is the stored origin of the app, byte for byte.

A write by an outside agent runs only after the person tapped Allow for exactly those values. The values and the approval live in JulOS; the AI app only carries them.

## 2 Who may ask

Only **the AI app's key**: the key needs the scope `statements` (new) and its app link must be the one JulOS was linked to the AI app with (`ai.link`). The same check now guards the old door `POST /api/tools/v1` (before, any app key with the scope `tools` could use it). **How the scope `statements` is granted:** it is not a tick and cannot be edited by hand. JulOS gives it to the key of the app whose origin is the AI app JulOS is linked to (`ai.link`), and to no other key: when that app connects (`AppLinkService`; a key that had it and connects as another app loses it), or, if it connected first, when "KI-App verbinden" completes (`AiLinkService.GrantStatementsAsync`). Saving the scopes of a key in the settings (`PUT /api/ai/apps/{id}`) never drops it from a key that has it and never grants it to a key that has none (the page lists no tick for it).

The checks of every key door, in this order (`ToolKeyAuth`): 1 `mcp.enabled` switch (503), 2 limiter for wrong keys per address (429), 3 key (401), 4 key not blocked (403 `app_blocked`), 5 scope (403 `scope_missing`), 6 the key's link is the AI app's (403 `not_ai_app`), 7 `X-Tool-Client` and `X-Tool-Client-Name` (400 `bad_client`).

## 3 Key doors

No cookie. Each is an **exact method and path pair** in `ApiGuard` (`McpStatementDoor.IsKeyPath`), never a prefix, with its own body cap (16 KB for the two with values, 1 KB for the others). Errors are `{error:{code,message}}`.

| Route | Body | Answer |
|---|---|---|
| `POST /api/tools/v1/statement` | `{sub, app, kind: "agent"\|"assistant", tool, arguments, outside?, proposal?}` | `200 {statement, mode, expiresAt}` |
| `POST /api/tools/v1/proposals` | `{sub, app, kind, tool, title?, danger: "routine"\|"dangerous", arguments, preview?, reason?}` | `201 {proposal, state: "waiting", notified}`; the same values already open: `200`, same id, no new push |
| `GET /api/tools/v1/proposals/{id}?wait=0..25` | – | `200 {state, gone, decidedAt?, usableUntil?, resultCode?}`, never values; long poll, 20 open waits per key |
| `POST /api/tools/v1/proposals/{id}/gone` | – | `204`: the agent stopped waiting |
| `POST /api/tools/v1/proposals/{id}/values` | – | `200 {tool, arguments}`: the approved values of a "gone" request, once |
| `POST /api/tools/v1/proposals/{id}/end` | `{code}` `[a-z0-9_]{1,64}` | `204`: the AI app is done |

- **`statement` checks, in order:** the body; 120 a minute per client and 600 per key; tool name shape; the arguments can be fingerprinted (`400 bad_args`: a number beyond ±2^53 or one that does not read back the same, a name used twice at any depth also in another case, a lone surrogate, in a name or a text); JulOS can sign (`503 signing_unavailable`); app, person and role (one `404 not_found` for every cause); the client (`403 person_mismatch` when it belongs to someone else, `403 client_blocked`); the level (`403 not_permitted` for none); then the mode.
- **Target:** the app is found by its origin (`AppLinkStore.FindByOriginAsync`), not revoked, with a sign-in entry that is enabled, and it is not the AI app. The person is found by `sub` (`users.oidc_sub`), the account confirmed, and holds a role in that app. Unknown app, unknown person, unconfirmed account, no role and the AI app itself all give **the same 404, byte for byte**, and make no client.
- **Client:** found by the AI app's key and `X-Tool-Client`. On first sight it is made **for this person** with the `kind` the call names; the kind is fixed from then on. Level none for every app until the person raises it.
- **`proposal`:** the statement is `approved` only if one conditional update moves that request from `approved` to `used` for the same person, client, app, tool and fingerprint inside its 5 minutes. Otherwise `409 approval_not_usable`; there is never a quiet fallback to a lower mode.
- **`proposals`:** the effective level must be `propose` (`403 not_permitted`), `critical` is refused (`400 critical_refused`). Limits: 5 waiting per client, 20 per person, 10 new per client per hour (`429 too_many_waiting`); the count and the insert run in one transaction under an advisory lock on the person (`pg_advisory_xact_lock`), so calls at the same moment cannot pass together.
- **`values`:** own client only, only while the request is `approved` **and** `gone`, inside its 5 minutes, **once**; the values are wiped in the same step. Anything else `409 values_not_available`.
- **History:** one line per call in `mcp_audit` (client, tool, app name, `stmt:<mode>` or the refusal code). Never a value.

## 4 The mode

`ToolModeRules.Decide(isMethod, level, kind, outside, trusted, approvalTaken)`, a pure function with a test for every cell. It runs only after every refusal has passed.

1. A taken approval: **approved**.
2. `tools/list`, `ping`, `initialize`, or level `read`: **read**.
3. Level `propose` and either (kind `assistant` and `outside` false) or the client is **trusted** (owner's decision 2): **freed**.
4. Everything else: **read**. An outside agent that is not trusted is never freed. A missing `outside` counts as true.

`freed` still means only "the person freed this tool": the app's own per-person list decides, and the app never frees a Dangerous tool.

**Trust switch** (per client): set only by that client's person, with the second factor (`PUT /api/mcp/clients/{id}/trusted`), with the warning "this agent may have read web pages or mails; trusted, it may use your freed tools without asking". Turning it off (`DELETE`, no second factor) takes effect at the next statement.

## 5 The statement

`typ: tool+jwt`, ES256, the sign-in centre's key (same JWKS). Claims: `iss` (the hub), `aud` (the stored origin of the app, never normalised, never taken from the request), `sub` (`users.oidc_sub`), `azp` (`ai`, the AI app's client id), `cli` `{id, name}`, `tool`, `args` (43 characters), `mode`, `stp` (only when true), `jti` (128 bit), `iat`, `exp` = `iat` + 30 s. JulOS never signs `approved` without a used request of the same person, never for a `sub` other than the client's bound person, never for an `aud` that is not an active link. `ReadHintAsync` refuses `tool+jwt`, so a statement cannot be used as an `id_token_hint`.

## 6 Approval flow (with the owner's decisions)

1. The agent calls a tool; the AI app gets a `read` statement and calls the app; the app answers `approval_needed` with a preview.
2. The AI app posts the request. JulOS hashes the arguments itself, seals them (SecretBox, bound to the row), stores it `waiting`. **A waiting request never expires** (decision 4): it stays until Allow or Deny. The agent always waits for the person; the AI app keeps its call open (progress notices at most every 60 s, to be checked live: Claude Code moves a call to the background after 2 minutes).
3. **Push**: only to the bound person, names and codes only (app, client, raw tool name, id, count). During the person's **quiet hours nothing is sent** (decision 3): the request is marked `held` and the minute worker sends one push for everything that waits when the quiet hours end. At most 10 a hour.
4. **Allow** (`POST /api/mcp/approvals/{id}/approve` `{fingerprint}`): the fingerprint the sheet showed is echoed back. Checks in this order, all before anything is used up: own row (404 otherwise, the admin too), state `waiting`, fingerprint, the client still active and still at `propose`. Then, **only for a request marked dangerous** (decision 1): a fresh second factor is used up. The request becomes `approved` for 5 minutes, and `stp` is stored with it. The statement then carries `stp: true`.
   - The mark "dangerous" comes from the AI app and is not trusted. If it relayed a dangerous tool as routine, the app refuses an approved Dangerous call without `stp`; the AI app asks again as dangerous and the person approves again with the second factor.
5. **Deny** (`POST .../deny`, optional `stop`): no second factor, values wiped; `stop` also sets this client to `read` for this app and cancels its other open requests there.
6. **The AI app uses the approval within 5 minutes**, or it expires and shows "Not run". After an unclear failure it never retries.
7. **Agent gone** (decision 4): if the call ends first (agent stopped, chat closed, timeout) the AI app says `POST .../gone`; the sheet says so. **Allow on a gone request still runs exactly those values**: the AI app's worker (polls at most every 15 s, or the long poll) sees `approved`, fetches the values with `POST .../values` (once, own client, then wiped), asks for the approved statement with the same arguments, calls the app and reports `POST .../end`. The sheet and the bell show Done or Failed with the code. Asking again with the same values from a new call clears `gone`.
8. **Minute worker:** `approved` past `usable_until` becomes `expired`; `used` without an end for 15 minutes becomes `failed` (`no_end`); the values of every finished request are wiped; a request whose client is gone is cancelled; held pushes go out.

Lowering a client's level (or blocking or deleting it) cancels its waiting and approved requests.

## 7 Person routes

Behind the session and the origin check. Every route matches `user_id` to the session's user and answers 404 otherwise.

- `GET /api/mcp/approvals`, `GET /api/mcp/approvals/{id}`: the list has no values; the detail has the values as JSON text, the fingerprint, and what the app and the agent said (relayed, unchecked).
- `PUT /api/mcp/clients/{id}/apps/{linkId}` `{level: none|read|propose}`: only for apps the person holds a role in; with the second factor (the generic rule for `PUT /api/mcp`).
- `GET /api/mcp` also returns each client's kind, trust, levels and the apps the person may set levels for.
- `StepUpPolicy`: exempt are Allow (it asks for the factor itself, dangerous only), Deny and `DELETE .../trusted`.
- Security history: `tool.approve`, `tool.deny`, `mcp.client.app`, `mcp.client.trust`, `mcp.client.untrust` with names and ids, never a value.

## 8 Data

`database/041_tool_statements.sql`: `ai_apps.scopes` may hold `statements`; `mcp_clients.kind` and `.trusted`; table `mcp_client_apps` (no row = none); table `tool_proposals` (state, `gone`, `stp`, `values_taken`, sealed `args_sealed`, `notified`, `usable_until`). `mcp_audit` is unchanged. JulOS keeps the last 500 finished requests per person; open ones are never pruned. JulOS does not store `jti`: the app's replay list enforces single use.

## 9 Stopgaps and limits

- **Which app a statement is for:** only an app with a live link with the right `tools` and an id of its own; its origin is the `aud` and its client id the claim `app`. The owner writes neither (decision 106; the table `tool_apps` and `/centre/tools/apps/<id>` of decision 24 are gone).
- **`ToolArgs`** is a marked copy of base's (agent rule C-14) with the exact-number refusal and a name-twice check; `ToolArgsTests` carries RFC 8785's and base's vectors, so a drift fails here and in base.
- An app restart inside 30 s lets a captured statement be shown again (base's replay list is in memory; base's writes also record the use in their transaction). Told to base as a known limit.
- A waiting request has no end of its own now (decision 4): the person can deny from the list. A request of an agent that is gone for good stays until denied; a cleanup rule for very old ones is open (see follow-ups).
- **Connecting the AI app twice** (the base's "The centre" for signing in, "Another app" for `tools`): a connect changes only what it asks for (`AppLinkService.LinkAsync`: `keepSignIn`, `keepTools`, `keepNotify`), so the second does not revoke the first. Each connect still gives the app a **new key**, so the tools connect must be the last one (the AI app's docs say so).
- A second person on the AI app: a client of the AI app belongs to the person named at first sight; another person naming it gets `person_mismatch`. The old tool door still gives its clients to the key's owner: aligning it comes before the AI app has a second person.

## 10 Follow-ups

- **Base:** refuse an `approved` call to a Dangerous tool without `stp`; refuse non-exact numbers at the gate; note the replay window after a restart; share `ToolArgs`.
- **AI app:** everything in part 6 for the AI app's side (statements, long wait with progress, `gone`, the worker, `values`, `end`, no retry), kinds and the person of a client, `outside`.

## 12 The pages for the person

One standalone page, `wwwroot/approvals.html` (`approvals.js`, `approvals-logic.js`, `approvals.css`), built from **base's look kit** and nothing else of JulOS's look. The kit is a copy of base's `Base.Ui/Kit` in `wwwroot/kit/` (stopgap, agent rule C-14: never edit it there, change it in base and run `scripts/sync-kit.sh <base-repo>`); only this page links `kit/tokens.css` and `kit/kit.css`, the rest of JulOS is untouched (a test checks it). German and English (`ap.*` in `i18n/`, the language of the person's setting).

- **List** (`#`, "Anfragen"): the open ones on top (waiting, allowed, running), the finished ones of today below, then earlier; tags wait, dangerous (soft red), Agent weg, allowed, done, failed, denied, expired, ended. Refreshes every 15 s, when the tab shows again and when a push arrives. A tap opens the sheet.
- **Sheet** (`#<id>`, from the push and the list; `GET /api/mcp/approvals/{id}`): app and client, how long ago, the app's title (or the tool name in words), the raw tool name with its tag, the values exactly as they will be sent (text only), the app's preview line, the quiet lines ("May have read text from outside" unless the client is the AI app's own assistant; "The agent is not waiting any more. Allow still runs it." for a gone request), **Ablehnen** and **Erlauben**. Allow echoes the fingerprint the sheet showed. A request the server marks as needing the second factor shows **Mit Passkey** (a passkey through the existing step-up, `confirmWithPasskey`) with the code of the authenticator app as the other way (the only way where the browser has no passkeys). After Allow or Deny a result card ("Erlaubt", "Abgelehnt"); it never claims the action is done, because the AI app runs it afterwards (the list shows done or failed later). A request that is not waiting any more opens read-only. **Nothing the person approves is hidden without a mark:** zero-width and bidi marks are removed and runs of white space collapse (so padding cannot push a payload out of view); a value over 600 characters, a preview over 300 and more than 40 values are cut with a visible "… +N Zeichen" or "und N weitere Werte", and one "Alles zeigen" shows everything in a box that scrolls. The raw tool name always stands beside the app's title (sheet and list rows), because the title is the app's word and unchecked. While a sheet is open a new address or a message from the worker never swaps it: the sheet offers "Eine andere Anfrage wartet" with a button. Closing the sheet (Esc) during a passkey or code prompt cancels that decision before anything is sent. The service worker caches the page, its script, styles and the kit together.
- **Agent rights** (`#rights`; `GET /api/mcp`, `PUT /api/mcp/clients/{id}/apps/{linkId}`, `PUT` and `DELETE .../trusted`): per agent and per app Aus / Lesen / Fragen, and the trust switch with the warning from part 4 in the second-factor sheet. Every change asks for the second factor (the generic rule), turning trust off does not. After a failed or cancelled change the page shows the server's state again.
- **Bell** (`noticefeed.js`): one row for each waiting request, group "KI-Anfragen", title "<Client>", text "<title> in <app>", button "Prüfen" (opens the sheet in a new tab); a decided request is gone at the next load. It has no number at the server, so "Erledigt" on such a row only hides it until the next load.
- **Not in this slice:** the "stop" variant of Deny (`stop` sets the client to Read for the app; the design has no control for it), the agent's `reason` text, and a link from the settings page (the bell, the push and `/approvals.html` are the ways in).

## 11 Tests

`ToolArgsTests`, `ToolStatementTokenTests`, `ToolModeRulesTests`, `ToolProposalStoreTests`, `ToolStatementDoorTests` (security tests named for what they refuse), `RouteSecurityTests` (the six key paths are listed); on the page side `tests/frontend/approvals.test.mjs` (values, tags, times, the push text, the bell row, the kit stays on this page).
