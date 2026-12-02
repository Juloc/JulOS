# Access for AI agents (MCP): stage 1 and the shared terminal released, stage 2 built, stage 3 planned

Status (2026-11-29):

| Stage | State |
|---|---|
| **1, read** (seven host tools, clients and keys, history) | **released in 0.34.0** |
| **Shared terminal** (four terminal tools, [MCP-TERMINAL.md](MCP-TERMINAL.md)) | **released in 0.34.0** |
| **2, propose** (`action_propose`, `action_state`, `logs_read`, approval by the owner) | **built, not merged**: branch `claude/mcp-stufe-2-d721bf` (2026-11-26, 8 commits, migration 030, tests). It no longer merges cleanly with `main` (see [SCOPE-HUB.md](SCOPE-HUB.md), part B) |
| **1b, pairing by code** | planned, not built |
| **3, commands** | planned, not built; needs its own security review first |

The owner's wish dates from 2026-11-26. See [What is built](#what-is-built-phase-1). This opens the tool server that [ASSISTANT.md](ASSISTANT.md) plans for the assistant ("exposing it to the outside is later; it is the same server") to an outside client: Claude Code on a development machine, with a key of its own.

## Why

Today an agent that has to look at a host drives the JulOS web page in a browser, or gets a shell on the machine. Both are the wrong tool: the page is made for people, and a shell is far more power than "how full is the disk". JulOS already knows every host through its agents ([HOST-AGENT.md](HOST-AGENT.md)) and already has the rules for changing one (keys, confirmation, history). An agent should use exactly that, through one small door.

## What it is

```
Claude Code ──(key of the client)──▶ JulOS /api/mcp/v1 ──▶ host agents (the existing link)
                                       │
                                       └─ same keys, same confirmation, same history as the page
```

- **Off by default.** One switch in Settings, *Zugänge für KI-Agenten*. While it is off the path answers `503 mcp_disabled`.
- **A client** is registered in Settings like an app of the AI gateway ([AI-GATEWAY.md](AI-GATEWAY.md)): a name, a key (256 bits, shown once, stored as SHA-256), the hosts it may see, a level per host, an optional end date. It can be blocked, re-keyed or deleted at once. Every change needs the second factor and is written to the security history.
- **The protocol** is MCP over HTTP: `POST /api/mcp/v1` with JSON-RPC (`initialize`, `tools/list`, `tools/call`). Stateless, no stream in phase 1. Written by hand in the server (three methods), no SDK.
- **The second reasoned exception** to "every API needs a session", next to `/api/ai/v1`: `ApiGuard` lets exactly this path through and the endpoint checks the key. The route list test covers it.

## Levels per client and host

| Level | What the client may do |
|---|---|
| `none` (default) | the host does not exist for this client |
| `read` | the read tools below |
| `propose` (stage 2, not released) | read, and ask for an action; **the owner approves each one** |
| `command` (stage 3, plan) | read-only commands from the checked list run by themselves; everything else is a proposal |

A client can never raise its own level, change settings, manage keys, touch the pause switch, or see a stored password, a token or the server key. No tool exists for any of that.

## Tools

**Phase 1, read (released)** (everything the host page already shows, same data, same limits):

| Tool | Answer |
|---|---|
| `hosts_list` | the client's hosts: name, online, system, agent version, what the agent can do |
| `host_status` | load, memory, disks, restart needed, health (`sysinfo`) |
| `host_updates` | pending updates, how many are security updates |
| `host_services` | failed and listed services |
| `host_docker` | containers with image, state and Compose project |
| `host_history` | the last entries of the action history (codes only, as stored) |
| `alerts_recent` | the last push messages ([PUSH.md](PUSH.md)) |

**Phase 2, propose (built on a branch, not released)** (the existing actions of [HOST-AGENT.md](HOST-AGENT.md#actions-stage-3), unchanged):

| Tool | What happens |
|---|---|
| `action_propose {host, action, target}` | the server checks everything `prepare` checks, stores a **proposal** and sends the owner a push message with host, action and target. Answer: `{proposal, state: "waiting"}` |
| `action_state {proposal}` | `waiting`, `approved`, `denied`, `running` (with the last output lines), `ok`, `failed`, `expired` |
| `logs_read {host, target, lines}` | logs of a service or container of the lists (10 to 200 lines); a proposal like any action unless the client has "logs without asking" for that host |

The owner opens the message, sees the usual sheet (host, action, target, warning by level) **in his own session**, and taps *Erlauben* or *Ablehnen*. Only then the server issues the confirmation and runs the action, exactly as if he had started it on the page: second factor, level of the action, pause switch, the agent's local word and the history apply unchanged. **The client cannot run anything itself; there is no tool for it.** A proposal is bound to the exact host, action and target, shows its age, is re-checked against the host's state before it runs, and is single use.

**Phase 3, commands (plan)** (together with the assistant's phase 2, one implementation): a free command on a host through a new helper verb with a fixed argument vector; modes "ask", "safe auto" (the short checked list: `df`, `free`, `uptime`, `systemctl status`, `journalctl` with a line limit, `docker ps`) and a time-boxed release by the owner; root only one command at a time with its own confirmation. Needs its own review.

**Later, each its own plan:** rolling out a stack (pull, recreate, health check) as one confirmed action, which would replace the clicks in the Compose manager; files through the Files tools; Proxmox depth.

## Connecting a client

1. Settings, *Zugänge für KI-Agenten*, *Neuer Zugang*: name, hosts, levels. JulOS shows the key once.
2. On the development machine the owner adds the server himself (the key is typed by him, never by an agent, and never appears in a chat):

```bash
claude mcp add --transport http julos https://julos.example/api/mcp/v1 --header "Authorization: Bearer $JULOS_MCP_KEY"
```

**One click instead (phase 1b):** *Mit JulOS verbinden*. A small program on the development machine asks JulOS for a pairing code and shows it; the owner confirms the code in JulOS and picks hosts and levels; the program receives the key and writes it into the local configuration (file mode 0600). Nobody copies a key. The same pairing can later serve the apps of the family.

## Security

- **Same keys as the page.** Nothing in this plan loosens the pause switch, the level of a host (`agents.control`), the agent's local word, the confirmation levels or the history. The client is one more requester, never an approver.
- **The key** opens `/api/mcp/v1` and nothing else. Wrong keys are limited per address before a key is checked (as in the AI gateway); a rate limit per client; at most a few open proposals per client.
- **What a tool returns** is capped (lines, characters) and passed through the same redaction as the assistant plans (anything that looks like a password, token or key is cut). Stored logins and the server key are never part of an answer.
- **Text from a host is data.** Container names, log lines and package names come from the machine and may be written by someone else. Tool answers carry them as plain fields; no tool acts on text found in an answer, and a proposal shows the owner the exact target, not a description by the model.
- **History.** Every call writes an entry (`mcp.call`: client, tool, host, result code; never an argument's content or an answer). Proposals write the events the actions already write, with the client's name next to the owner's.
- **What "read" gives away:** host names, addresses, container names and versions of everything the client may see. A client with `read` on all hosts knows the whole installation. Give a client only the hosts it needs, and never put what it read into a public repository.
- **Tests** (security-critical, so automated): no key and wrong key, a blocked client, a host outside the client's list is "not found", no tool for running or approving, a proposal cannot be approved with the client's key, an approval of an older proposal for a changed target is refused, no stored secret in any answer, the route list.

## Phases

| Phase | Content | Done means |
|---|---|---|
| 1 (released in 0.34.0) | switch, clients and keys in Settings, the endpoint, the seven read tools, history | Claude Code on the development machine lists the hosts and reads their state without a browser |
| 1b | pairing by code | a client is connected without anyone copying a key |
| 2 (on a branch, not merged) | proposals with push and the approval sheet, `logs_read` | an agent asks to restart a container; the owner taps *Erlauben* on the phone; the result comes back to the agent |
| 3 (plan) | commands (with the assistant) | see above; own review first |

What is missing for stage 2 and 3, and the owner's part, is in [SCOPE-HUB.md](SCOPE-HUB.md).

## What is built (phase 1, released in 0.34.0)

Settings, *KI*, *Zugang für KI-Agenten* (`mcp.js`); server in `src/JulOS.Frontend/Mcp/`, rules in `McpRules`, stores in `Data/McpClients.cs`, migration `029_mcp.sql`. Tests: `McpTests.cs`, `RouteSecurityTests`, `tests/frontend/mcp.test.mjs`.

- **Switch** (off by default, `mcp.enabled` in the instance settings). While off, `POST /api/mcp/v1` answers `503` with `data.code` `mcp_disabled`, before any key is looked at.
- **Clients** (settings, `/api/mcp/...`, behind the session, every change needs the second factor and is written to the security history as `mcp.enable`, `mcp.disable`, `mcp.client.create|edit|block|unblock|key|delete`; the key never appears there): name, key (`jos_mcp_` and 256 random bits, shown once, only the SHA-256 is stored), hosts with a level, optional end date, block, new key, delete. A client belongs to the user who created it and sees only that user's hosts.
- **Levels in this phase:** `none` (no row) and `read`. The column accepts `propose` and `command` already, but the server refuses to set them and treats any stored value other than `read` as no access, so a later phase cannot be switched on by accident.
- **The endpoint:** `POST /api/mcp/v1`, JSON-RPC 2.0, stateless, no stream, no SDK. Methods: `initialize` (answers the asked protocol version if it is `2025-06-18`, `2025-03-26` or `2024-11-05`, else `2025-06-18`), `tools/list`, `tools/call`; also `ping` and messages without an id (`notifications/initialized`, answered `202`), because a client sends them. No batches. HTTP errors carry a JSON-RPC error with `data.code`: `401 missing_key|invalid_key`, `403 client_blocked|client_expired`, `413`, `429 rate_limited` (with `Retry-After`), `503 mcp_disabled`; unknown tool or method are JSON-RPC errors in a `200`.
- **The seven tools** (all `readOnlyHint`): `hosts_list`, `host_status`, `host_updates`, `host_services`, `host_docker`, `host_history` (`limit` 1 to 50, default 20), `alerts_recent` (`host` optional, `limit` 1 to 50, default 20). `host` is the id from `hosts_list` or the exact name (case-insensitive; two hosts with the same name: use the id). They go through the same server code as the host page (`HostInfoService`: same cache of 60 seconds, same parsers and limits, no `fresh`; the host history; the alert list), so an agent cannot make the agents work harder than the page can. `host_updates` shows at most 200 packages (the counts stay complete). A tool answer is the JSON text in `content[0].text`; a failure is `isError: true` with `{"error": code}` (`host_not_found`, `bad_args`, `too_large`, `internal_error`). `hosts_list` states: `online`, `offline`, `no_agent`; it leaves out stored logins and connection details.
- **Not found:** a host outside the client's list answers exactly like one that does not exist.
- **Limits:** 20 wrong keys a minute per address (own counter, separate from the AI gateway; checked before a key is compared), 60 calls a minute per client (fixed in code), request body 64 KiB, answers at most 100,000 characters (longer is an error, never cut JSON). The address is the one JulOS sees: behind a proxy set the trusted proxies, as for the AI gateway.
- **Redaction:** every string in an answer goes through `McpRedact`: private key blocks, passwords in URLs, `Bearer` values, `name=value` and `"name":"value"` where the name sounds like password, secret, token, key or credential, known key shapes (`jos_…`, `sk-…`, `ghp_…`, JWT, AWS), long hex and long mixed-case base64 runs. A false alarm costs a word, a hit costs a secret. **For phase 2:** the filter for long hex runs also blanks container ids and image digests in `host_docker`; phase 1 can live with that, but phase 2 needs targets that go through the name from the list, or an exception for that one field. Container images that merely carry such a word (`password-manager:latest`) stay.
- **History:** every call of a client writes a row to the table `mcp_audit` (client, tool, host name, short result code like `ok`, `offline`, `host_not_found`; never an argument, an answer or a key); calls that are refused for a blocked or expired client are written too (tool `-`), calls over the rate limit are not (that would let a flood fill the table). Shown in the settings (last 15), and only to the user the client belongs to; the 2,000 rows are kept per user. **Decision beyond the plan:** a table of its own and not `security_audit`, which keeps only the last 500 rows, so that a busy agent cannot push the owner's own changes out of the security history. For `tools/call` the entry is written **before** the data leaves the gate: if the write fails, the answer is `internal_error` without data (as with host actions: no entry, no action); `initialize`, `tools/list` and refusals carry no host data and stay fail-open. A client name is unique per user, and so is the limit of 50 clients.
- **Text from a host is data:** `initialize` tells the client so in its `instructions`; no tool acts on text it found.
- **Shared terminal (released in 0.34.0):** four more tools (`terminals_list`, `terminal_read`, `terminal_send`, `terminal_wait`) for a terminal tile the owner shares with one client, with its own limit of 120 calls a minute; see [MCP-TERMINAL.md](MCP-TERMINAL.md#as-built).
- **Left out on purpose:** logs (phase 2), proposals and approvals (phase 2), commands (phase 3), pairing by code (phase 1b), a per-client rate setting, a stream (`GET /api/mcp/v1` answers 405).
- **Not verified:** Claude Code itself connecting to the endpoint (checked with `curl` only, see the report of the build), several users, a real agent on a real host (the tests use a fake agent in memory), the settings page on a real phone.

## The tool door for the AI app (A5, `POST /api/tools/v1`)

[AI-APP-PLAN.md](AI-APP-PLAN.md) row A5: the AI app (`ai`) will serve the agents' MCP door and take the tools from sources, JulOS being the first. This is JulOS's side. JulOS's own `/api/mcp/v1` stays unchanged until A6.

- **Key and scope:** the call carries the key of an app (`Authorization: Bearer`) that has the new scope **`tools`** (a connect tick, pre-ticked when the app asks for it and the owner can untick it; a connect with only this tick is allowed: "Werkzeuge für KI-Agenten (über die KI-App)", asked for with `want=tools`; the key's owner is the person who ticked it). Without the scope: 403 `scope_missing`; blocked key: 403 `app_blocked`; wrong key 401 with the same per-address lockout as the other doors; the MCP switch off: 503 `mcp_disabled`.
- **Answers:** a JSON-RPC `result` or `error`, HTTP 200. Only refusals of the line carry another status: 401 `missing_key`/`invalid_key`, 403 `scope_missing` and `app_blocked`, 429, 503 `mcp_disabled`. Everything else (`bad_client`, `no_owner`, `too_many`, a blocked access, a bad body) is a JSON-RPC error with status 200.
- **Methods:** `tools/list` and `tools/call` only (anything else `method_not_found`). Tool names come without a prefix (the AI app adds `julos.`). The tools are the same code as the own door (`McpTools`, `McpTerminalTools`, the same request handling `ServeAsync`): levels per host, shares, 60 and 120 calls a minute **per client**, answer caps, redaction, the history.
- **Clients:** every call names its AI client: `X-Tool-Client` (1 to 64 characters `A-Za-z0-9_-`) and `X-Tool-Client-Name` (**URL-encoded**, decoded 1 to 60 printable characters), else the JSON-RPC error `bad_client`. The first call of a new id creates an access of kind **via the AI app** (table `mcp_clients`, `via_app_id` and `via_client`, no key hash): named "über die KI-App: <name>", level **none** on every host until the owner raises it in Settings, Access for AI agents (second factor as today). It appears there without key and end date and its name cannot be changed; the shared-terminal list offers it like the others; the history writes it with that name.
- **Blocking and removing:** blocking the app key (AI settings) makes the door refuse all its clients (403 `app_blocked`, also new ones) and ends their shared terminals; unlinking the app (or taking the tick away when it connects again) deletes its via-accesses and their shares; deleting the app's entry cascades.
- **Not changed:** an access with its own key (own door) works as before; the app key opens no other route.
- **Tests:** `McpToolDoorTests` (scope, key and switch, headers, a new client with none, levels, a terminal tool only for a shared via-client, blocking, removal, rate limit), `AppLinkTests` (the tick). Not verified: the AI app itself calling the door (it does not exist yet).

## Phase 2 on the branch (not released)

Plan: [MCP-PHASE2.md](MCP-PHASE2.md). Branch `claude/mcp-stufe-2-d721bf`, built 2026-11-26 on top of stage 1, **not merged**. Read from the branch, not run again for this page: migration `030_mcp_proposals.sql` (table `mcp_proposals`, column `mcp_client_hosts.logs_free`), the level *Vorschlagen*, the tools `action_propose`, `action_state` and `logs_read`, the routes `GET /api/mcp/proposals`, `GET /api/mcp/proposals/{id}`, `POST …/approve` (second factor) and `POST …/deny`, a one-minute timer that expires proposals after 24 hours, a push message that ignores quiet hours, the approval sheet and the list *Offene Vorschläge* in Settings, `via mcp:<client>` in the host history. Limits: 5 waiting proposals per client and 20 per user; reboot and power off of the machine JulOS itself runs on are refused. Tests: `McpProposalTests.cs` (backend, 295 lines) and `tests/frontend/mcp.test.mjs`.

What stands between the branch and a release: it is 129 commits behind `main`, and a trial merge conflicts in `README.md`, `docs/MCP.md`, `docs/SECURITY-REVIEW.md`, `PushPayload.cs`, `StepUpPolicy.cs`, `McpGateway.cs`, `McpJson.cs`, `McpTools.cs` (the terminal tools of 0.34.0 live there too), `alerts.js`, `i18n-errors.js`, `i18n/de.js`, `i18n/en.js`, `sw-push.js` and `sw.js` (the service worker version must be raised past the current one). Migration `030` is still free on `main`. The browser tests (`deploy/dev/e2e.sh`) and a real phone with push were never run for it.

## Not covered

No effort estimate. The assistant itself ([ASSISTANT.md](ASSISTANT.md)) is a separate plan that will use the same tools. This plan moves the order in [BACKLOG.md](BACKLOG.md) ("only fixes until the shared base"): the owner asked for it directly.
