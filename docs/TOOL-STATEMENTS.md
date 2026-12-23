# Hub statements for app tools, and the approval of writes

This is the contract of the AI app's tool door in JulOS, written from the code (decisions 22 to 27, 31, 32, 106 and the base's decision 575). Names are placeholders: `hub.example.com` (JulOS), `ai.example.com` (the AI app), `notes.example.com` (an app with tools). Where this file and the code disagree, the code is right and this file is wrong: fix it.

## 1 What it is

An agent (Claude Code, the AI app's own assistant) calls a tool of an app through the AI app. The app does not trust the AI app to say who calls or whether a person agreed. **JulOS signs one short statement per call** with the sign-in centre's key and the app checks it:

- **who:** the person (`sub`) and the client of the AI app (`cli`); **what:** the tool and the fingerprint of the arguments (`args`, made by JulOS from the arguments it was sent); **for whom:** `aud`, the origin of the app from its link;
- **how it claims its right:** `mode` is `read`, `approved`, `freed` or `chat`. JulOS picks it from its own records, never from what the AI app says.

A write by an outside agent runs only after the person pressed Allow for exactly those values (or said yes for the chat, for normal tools). The values and the approval live in JulOS; the AI app only carries them. The AI app never learns the person's password, session or a second factor.

## 2 Who may ask, and which app is a target

- **Only the AI app.** Its address is the setting `tools.ai_origin`. **One-click (decision 113):** when the owner installs the AI app (catalog id `ai`) in the store, JulOS sets it itself, in the transaction of the install: the install code of the store for `ai` carries the right `aihost` ("this app is the AI app of JulOS", with `signin`, `tools`, `notify`; never `ai`, which would make an entry at itself), and only a code of the store may carry it (a code the owner makes by hand drops it, an install request with it whose code is not the store's is refused, a consent grant of it sets nothing). The history says `tools.ai_origin`, the address and "by the store install"; a second install of the AI app at its own address is not refused as "own". The owner can still set or clear it by hand on `/centre/tools` (with a step-up). The door answers 401 to everybody until it is set. Only the connect key of the app at that address, with the scope `tools`, comes in (`ToolDoors.Check`: key by `Authorization: Bearer`, no cookie, no origin check). Wrong keys are counted per address by the base. While an AI app is set, the discovery document names `julos_ai_azp` (`ai`, the `azp` of every statement): an app's base tool door pins it for a call that carries the statement alone, without the AI app's key at the app (decision 113).
- **Every call names a client:** `X-Tool-Client` (1 to 64 of `A-Za-z0-9_-`) and `X-Tool-Client-Name` (URL-encoded, 1 to 60 printable characters), else 400 `bad_client`. Limits: 120 calls a minute per client and 600 per key (429 `rate_limited`).
- **The handover (decision 113).** After its install the AI app hands JulOS the key for its right `apps.manage` at `POST /api/ai/v1/handover` (part 3), so the entries for the other apps need no hand step either. **The list of the targets** is `GET /api/tools/v1/apps` (part 3).
- **A target is an app of the centre** that is enabled and has a **live link with the right `tools` and an id of its own** (`ToolStore.TargetsSql`): the link says the origin (the `aud`) and the id (the claim `app` of a chat statement). The owner writes neither. **The AI app itself is never a target.**
- **The person** is found by `sub` (`person_sub`), must be active and hold a role in that app (the owner of the centre is admin in every app). An unknown app, an unknown person, a missing role and the AI app itself give the same `404 not_found`, and make nothing.

## 3 The doors

All under `/api/tools/v1`, JSON, errors `{"error":{"code","message"}}`. Bodies: 16 KB for `statement` and `proposals`, 1 KB for the others. `chat` is optional everywhere: 1 to 64 of `A-Za-z0-9_-`, the id the AI app derives from its session (never the session itself).

| Route | Body | Answer |
|---|---|---|
| `POST /statement` | `{sub, app, kind: "agent"\|"assistant", tool, arguments, outside?, goesOut?, proposal?, chat?}` | `200 {statement, mode, expiresAt}` |
| `POST /proposals` | `{sub, app, kind, tool, title?, danger: "routine"\|"dangerous", arguments, preview?, reason?, chat?, goesOut?}`; for the press of a card `kind: "card"` and `card: {id, confirmedAt}` (part 10) | `201 {proposal, state: "waiting"}` (a card: `"approved"` or `"waiting"`); the same values already open: `200`, same id |
| `GET /proposals/{id}?wait=0..25` | – | `200 {state, gone, decidedAt?, usableUntil?, resultCode?}`, never values; long poll, 20 open waits per key |
| `POST /proposals/{id}/gone` | – | `204`: the agent stopped waiting |
| `POST /proposals/{id}/values` | – | `200 {tool, arguments}`: the approved values of a "gone" request, once |
| `POST /proposals/{id}/end` | `{code}` `[a-z0-9_]{1,64}` | `204`: the AI app is done (a second end is a no-op) |
| `POST /chats/end` | `{chat}` | `204`: the chat ended; its grants of this client end (also when nothing matched) |

- **`statement` refuses, in order:** the tool shape or the chat shape (400 `bad_request`); arguments that cannot be fingerprinted (400 `bad_args`); the target and the client (404 `not_found`, 403 `person_mismatch` when the client belongs to another person, 403 `client_blocked`, 409 `too_many`); level none (403 `not_permitted`); a given `proposal` that cannot be used (409 `approval_not_usable`, never a quiet lower mode); no key of the centre (503 `signing_unavailable`).
- **A client** is made on first sight **for this person** with the `kind` the call names (fixed from then on) and no level anywhere. At the limit of 50 clients, one that is active, has no level and no open request and has not been used for 30 days is removed to make room; otherwise `too_many`. The person can stop or delete a client (part 6).
- **`proposals`:** the client must have level `propose` (403 `not_permitted`), `critical` is refused (400 `critical_refused`). Limits: 20 waiting per client, 60 per person, 60 new per client per hour (429 `too_many_waiting`), arguments up to 64 KB (decision 147). The same values (client, app, tool, fingerprint) asked again while one is open give the same row, "gone" cleared; a waiting row takes the **stricter** `danger` and `goesOut` and the `chat` and `reason` of the latest call; an approved routine row is **cancelled** when the ask says dangerous, and a new request waits. The person is told after the write is committed (bell, toast, push, kind `approval`, names only); the answer does not say whether that worked.
- **`values`:** only while the request is approved and gone, inside its 5 minutes, once; the values are wiped in the same step (409 `values_not_available` otherwise).
- **History:** one line per call in `tool_audit` (client, tool, app name, `stmt:<mode>` or the refusal code), the last 2000 per person. Never a value.

### The handover of the AI app's key (decision 113)

| Route | Body | Answer |
|---|---|---|
| `POST /api/ai/v1/handover` | `{key}`: 20 to 200 printable characters (ASCII `!` to `~`), at most 2 KB | `204`; sending again replaces the key |
| `GET /api/tools/v1/apps` | – | `200 {"apps":[{"app","name","origin"}]}`: `app` is the id the app has itself (the claim `app`, the link's `client_id`), at most 200, by name; the AI app itself is not in it |

- **The handover is an own door** (`AiPaths`, `AiDoors`, service `HandOverAiKey`, no cookie, no origin): the bearer is the connect key of the app that holds the scope `aihost`, whose address is `tools.ai_origin` and whose link is `by_store`. A wrong key, a key without `aihost` and an app at another address: 401 `unauthorized` (wrong keys are counted by the base). A link that is not the store's: 403 `not_store_install`. A body that is not `{"key": ...}` of that shape: 400 `bad_request`; over 2 KB: 413. Errors are `{"error":{"code","message"}}`.
- **What JulOS does with it:** saves it with the base's `AppConnectionStore.SaveAsync` (kind `app`, the address of the AI app, the name of its link, scope `apps.manage`; the base seals it), which is what the entries at the AI app (`IAiEntries`) read. History: `ai.handover` with the address; the key stands in no log, no line and no answer.
- **The list of the apps** uses the same check as every door of this part (`ToolDoors.Check`: the key of the AI app with the scope `tools`), needs no client headers and reads `ToolStore.TargetsSql`, the same list the statement door resolves a call against.

## 4 The mode (`ToolModeRules.Decide`, pure, a test for every cell)

1. A taken approval: `approved` (one conditional update from approved to used for the same person, client, app, tool and fingerprint, inside 5 minutes).
2. A method (`tools/list`, `ping`, `initialize`), level `read`, or a tool that gives something to the outside (`goesOut` true, the app's `_meta.outside`; decision 147): `read`. No chat yes, session grant, automatic client or freed tool stands for such a call; it runs on rule 1 alone, and there only on a yes given on the sheet, never on a card's (409 `approval_not_usable`, the yes is not spent). **The AI app must say `goesOut` with both asks:** when it is missing, JulOS takes it as "no" and the earlier yeses count, because it does not see the tool's list entry; a value that is no true or false is refused (400). A request with `goesOut` offers no "for this chat" and no "for this session", and the press of a card waits for the sheet.
3. Level `propose` and the person's **yes for this chat** (same person, client, app and chat, not ended, at least a minute left): `chat`. Its claims are `chat`, `app` (the app's own id) and `cex` (the end, at most 24 hours after `iat`); no fingerprint and no `stp`.
4. Level `propose` and the client is **automatic** (decision 139: `tool_clients.auto`, set by the person's one tap): `chat`, with no stored yes. The claims are `chat` (the chat the AI app sent, else `auto`), `app` and `cex` = now + 15 minutes. History line `stmt:chat:auto`. The base's gate then runs a routine tool and refuses a dangerous one (`approval_needed`), which the AI app proposes and the person approves as always.
5. Level `propose` and either an assistant of the AI app with `outside` false, or a trusted client: `freed`. 6. Everything else: `read`.

| Client | Row in an app | Level in effect | Mode of a tool call |
|---|---|---|---|
| any | `none` (explicit) | none | refused `not_permitted` (an explicit no wins over automatic) |
| any | `read` | read | `read` |
| not automatic | none (no row) | none | refused `not_permitted` |
| not automatic | `propose` | propose | `chat` with a yes, else `freed` or `read` (rules 3 and 5) |
| automatic | none (no row) | propose | `chat` (rule 4) |
| automatic | `propose` | propose | `chat` (rule 4) |

A taken approval (rule 1) and a method (rule 2) come before all of this. Lowering an automatic client to `none` stores a row `none` (so it stays off); for a client that is not automatic it deletes the row as before. Turning automatic off ends the client's open requests and its yeses for a chat.

`freed` and `chat` still mean only what the person allowed: the app's own gate decides, never frees a dangerous tool and never lets a chat's yes cover one (`approval_needed`).

**"For this session" (decision 121)** is the one exception, for the tools of `ToolRules.SessionTools` only (today `open_terminal`) and only of the docker app, which is recognised by its link origin being the setting `store.dockerapp_origin` (never by an id the app calls itself; with no setting nothing is grantable). Before rule 3, a call of such a tool in a chat looks at a grant of exactly that tool (same person, client, app, chat, not ended, at least a minute left) and never at the normal chat grant. A running tool grant makes the statement `approved` for the fingerprint of the arguments of THIS call (no `stp`, no `via`, no `chat` claims), with no proposal and no card, and counts the use; the history result is `stmt:approved:session`. It is not used for a call that may carry outside text (`outside` true, which is also the default) from a client the person does not trust: that call gets a sheet. Finding a grant and counting its use are one update, so a grant that ends in the same moment is never used after its end; a grant with less than a minute left is not used, and a fresh press ends it and gives a fresh 24 hours (the same for the normal chat grant). A call of any other tool never looks at a tool grant.

## 5 The statement

`typ: tool+jwt`, ES256, the centre's key (same JWKS as the ID token). Claims: `iss`, `aud`, `sub`, `azp` (`ai`), `cli {id, name}`, `tool`, `args` (43 characters), `mode`, for `chat` also `chat`, `app`, `cex`, then `jti` (128 bit), `iat`, `exp` = `iat` + 30 s. **There is no `stp`:** a dangerous call needs no second factor, the press of Allow is the confirmation (base decision 575; a hub that still sends `stp` sends a JSON boolean, which the app ignores). `ToolSigner` checks the shape of every claim as the base's reader does, so JulOS never signs what the reader would refuse.

## 6 The person's side

Pages (session; each person sees only their own rows, an administrator's included; another person's row is 404):

- **`/approvals`** the open requests (waiting, allowed, running) and the finished ones; a row shows the AI app's title and the **raw tool name** beside it. Links to the two pages below.
- **`/approvals/{id}`** the sheet: client, app, tool, danger, state, what the AI app said (title, reason, preview, relayed and unchecked), the values exactly as they will be sent, "may have read text from outside" for an agent, "the agent is not waiting any more" for a gone request, the result code of a finished one. Buttons carry the fingerprint the sheet showed (a changed request is refused, `tool.fingerprint`).
  - **Waiting, routine:** *Only this time*, *For this chat* (only with a chat and a client that may still ask for writes), *Deny*, *Deny and stop access* (also puts the client back to `read` in this app and ends its other open requests and chat grants there).
  - **Waiting, dangerous:** *Allow this dangerous request* (no second factor, never a chat button), *Deny*, *Deny and stop*. For a request of a tool in `ToolRules.SessionTools` that carries a chat, the same sheet has *Only this time* and *For this session* (decision 121) with one line saying that all terminals of the app are allowed in this chat until the chat ends, 24 hours at most. *For this session* allows this request too and makes the tool grant; every other dangerous tool, a request marked routine and a request without a chat are refused it (`tool.no_session`).
  - **Allowed, not used yet:** *Deny* and *Deny and stop*; the yes can be taken back until it is used or expires (5 minutes, "Not run").
  - **What is shown is cleaned:** zero-width and bidi marks are removed, runs of white space collapse, the values are cut at 600 characters and the preview at 300 with a visible `… +N`, and *Show everything* opens the whole cleaned text. The fingerprint is made of the real bytes (`SheetText`).
- **`/approvals/chats`** every yes for a chat and every "for this session" (the tool's name stands beside the app's): end one or all (no proof). Ended by: you, all, access lowered, access blocked, expired, chat ended, link of the app ended.
- **`/approvals/clients`** per client its kind, state and level **in effect** in each app (also in an app that is no target any more; an automatic client shows `propose` where it has no row of its own); one button per client: *Allow in all apps* (one plain tap, no "Really?" and no proof, the owner's decision of 19 Dec) while it is not automatic, with the line "Automatic: reads and normal changes run, dangerous ones wait for your yes" and *Turn automatic off* (no proof, ends what waited) while it is; a form for a level (`none`, `read`, `propose`); *Trust* / *Stop trusting*; **Stop access** (the client is refused with `client_blocked`, its open requests and chat grants end) and **Delete** (levels, grants and open requests end; the same client coming again is a new one with no right).

Rights that **grow** ask "Really?" on the same page (decision 762 of the base; nobody signs in again): a level up, trust. Rights that **shrink** do not: a level down, stop trusting, stop, delete, deny, ending a chat grant. Lowering a level from `propose` ends that client's open requests and chat grants in the app. Unlinking an app ends every level, open request and chat grant for it. **Allow of a dangerous request asks no "Really?".**

Security history (names and ids, never a value): `tool.approve` (with `, dangerous` and `, chat` when so), `tool.deny`, `tool.chat.grant`, `tool.session.grant` (with the tool), `tool.chat.end`, `tool.chat.end_all`, `tool.client.level`, `tool.client.trust`, `tool.client.untrust`, `tool.client.block`, `tool.client.delete`, `tool.card` (a yes from a suggestion card, part 10), `tool.ai.set`, `tool.ai.reset`.

## 7 Data and the minute

Tables (migrations `003_tools`, `005_chat_end`, `006_app_links`, `013_drop_tool_apps`, `016_drop_proposal_columns`, `017_tool_cards`, `020_session_grant`, `029_tool_goes_out`): `tool_clients` (the AI app's client, unique by `via_client`, `active`, `trusted`, `kind`), `tool_client_apps` (level per app, no row is none), `tool_proposals` (state, `gone`, `values_taken`, `args_sealed` sealed with the server's key and bound to the row, `result_code`), `tool_chat_grants` (one open grant per person, client, app, chat and tool, at most 24 hours; `tool` null is the normal grant of all normal tools, a name is a "for this session" of that one tool), `tool_audit`. The columns `tool_proposals.stp` and `.notified` are dropped (migration 016); the signer has no `stp` any more. JulOS keeps the last 500 finished requests per person.

A request waits until the person decides (it never expires while waiting). The worker of the minute (`SweepToolApprovals`): approved and unused for 5 minutes becomes `expired`; used without an end for 15 minutes becomes `failed` (`no_end`); a request whose client is gone is cancelled; the values of every finished request are wiped; a chat grant that ran out is marked ended.

## 8 Limits that stand

- The fingerprint is the base's public `ToolArgs.Fingerprint` (base 2.0.1-dev.4, decision 578). JulOS refuses only input RFC 8785 forbids (a name twice, a lone surrogate, a number that is not finite); case twins and numbers a double cannot carry exactly are refused by the app's door on every call (decision 352), so a statement for them is signed but never runs.
- The base's list of used statements is in memory: a captured **read** statement could be shown again within its 30 seconds after a restart; a write records its use in its own transaction.
- An app that runs a base from before decision 575 still answers `step_up_needed` to an approved dangerous call without `stp`; it takes the new base to run it on the press.
- The AI app's side (statements, long wait, `gone`, `values`, `end`, `chats/end`, no retry after an unclear failure) is in the AI app's repository.

## 9 Tests

`ToolStatementTests`, `ToolAppsDoorTests` (the list of the targets), `AiHandoverTests` and `AiOneClickTests` (the handover door and the one-click install of the AI app), `ToolProposalDoorTests`, `ToolCardTests` (the press of a card, part 10), `ToolApprovalTests` (allow, deny, dangerous without proof, again with another mark), `ToolChatGrantTests`, `ToolSessionGrantTests` (the session choice), `ToolChatEndTests`, `ToolChatE2ETests` (a second host whose tool door takes the mode chat), `ToolClientTests` (stop, delete, the limit, the race, the AI app is no target), `SheetTextTests`, `ToolModeRulesTests`, `ToolDoorTests` (the list of routes), `LinkedToolsTests` (a link ends with its levels).

## 10 The press of a suggestion card (decision 110)

The AI app shows a suggestion as a card; the person's press on it comes to JulOS as a proposal of kind `card` and is approved at once (unless the person switched cards off, decision 111), so no second click on the sheet is needed. `POST /proposals` with `kind: "card"` (the client of the AI app's own assistant), the usual fields (`sub`, `app`, `tool`, `arguments`, `danger`, `title`, `preview`) and `card: {id, confirmedAt}` (`id` 1 to 64 of `A-Za-z0-9_-`, `confirmedAt` an ISO 8601 time). A card in any other kind, or a card with a wrong field, is 400 `bad_request`.

- **Refusals, in order** (after the checks of any proposal, which include the client's level `propose` in the app = the person's right to the tool): 403 `not_permitted` (nothing stored); 400 `card_stale` (older than 60 seconds, or more than 5 seconds in the future; the id is not spent); 409 `card_used` (this client used the id before); 429 `too_many_waiting` (the id is given back).
- **`approved`:** a new request of a routine tool, while the person has had fewer than 30 presses approved at once in the last hour, is stored, approved for 5 minutes and marked `card`. The values are sealed and fingerprinted as for any proposal. The AI app then asks for the statement with `proposal: <id>` as always: it is a normal `approved` statement with the extra claim **`via: "card"`**, taken once, for exactly these values. The base's gate refuses `via: "card"` for a dangerous tool (base decision 612), so the danger mark the AI app sends is not what protects the person. No notice is sent (the person has just pressed); the history line `tool.card` ("Bestätigt in der KI-App" / "Confirmed in the AI app", the id, the app and the tool) says it.
- **`waiting`** (the answer is the normal one, the person approves on `/approvals`): the request is marked dangerous, the person is over 30 presses in the hour, the person switched cards off (decision 111), or the same values are already open. A card id is spent by it all the same. The statement of such a request has no `via`.
- **One person's:** the proposal belongs to the person of `sub` and of the client (403 `person_mismatch` for another person's client); the statement, the sheet and the state of a card are as private as those of any request.
- **Tables:** `tool_cards (client_id, card_id)` primary key, the person, the time and `immediate` (the count of the hour); rows are kept two days. `tool_proposals.card`. A card-approved request does not count toward the 60 new requests per client per hour.
- **The person's switch (decision 111):** the setting `tools.cards` (person scope, on when not set), on the page `/settings/ai-julos` (Settings, Personal, AI, the tab "JulOS"; services `ReadCardChoice`, `SaveCardChoice`, the caller's own setting only). When the person of the card has it off, the press is no yes: the answer is `waiting`, the card id is spent, no `tool.card` line is written and the statement has no `via`; the person approves on `/approvals` as for any request. Another person's switch is never read.
