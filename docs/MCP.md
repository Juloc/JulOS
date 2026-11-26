# Access for AI agents (MCP): phases 1 and 2 built, the rest planned

Status: **phases 1 (read) and 2 (propose) are built on branches, not released** (owner's wish 2026-11-26); phases 1b and 3 are planned and **not built**. See [What is built](#what-is-built-phase-1) and [phase 2](#what-is-built-phase-2). This opens the tool server that [ASSISTANT.md](ASSISTANT.md) plans for the assistant ("exposing it to the outside is later; it is the same server") to an outside client: Claude Code on a development machine, with a key of its own.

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
| `propose` | read, and ask for an action; **the owner approves each one** |
| `command` (phase 3) | read-only commands from the checked list run by themselves; everything else is a proposal |

A client can never raise its own level, change settings, manage keys, touch the pause switch, or see a stored password, a token or the server key. No tool exists for any of that.

## Tools

**Phase 1, read** (everything the host page already shows, same data, same limits):

| Tool | Answer |
|---|---|
| `hosts_list` | the client's hosts: name, online, system, agent version, what the agent can do |
| `host_status` | load, memory, disks, restart needed, health (`sysinfo`) |
| `host_updates` | pending updates, how many are security updates |
| `host_services` | failed and listed services |
| `host_docker` | containers with image, state and Compose project |
| `host_history` | the last entries of the action history (codes only, as stored) |
| `alerts_recent` | the last push messages ([PUSH.md](PUSH.md)) |

**Phase 2, propose** (the existing actions of [HOST-AGENT.md](HOST-AGENT.md#actions-stage-3), unchanged):

| Tool | What happens |
|---|---|
| `action_propose {host, action, target}` | the server checks everything `prepare` checks, stores a **proposal** and sends the owner a push message with host, action and target. Answer: `{proposal, state: "waiting"}` |
| `action_state {proposal}` | `waiting`, `approved`, `denied`, `running` (with the last output lines), `ok`, `failed`, `expired` |
| `logs_read {host, target, lines}` | logs of a service or container of the lists (10 to 200 lines); a proposal like any action unless the client has "logs without asking" for that host |

The owner opens the message, sees the usual sheet (host, action, target, warning by level) **in his own session**, and taps *Erlauben* or *Ablehnen*. Only then the server issues the confirmation and runs the action, exactly as if he had started it on the page: second factor, level of the action, pause switch, the agent's local word and the history apply unchanged. **The client cannot run anything itself; there is no tool for it.** A proposal is bound to the exact host, action and target, shows its age, is re-checked against the host's state before it runs, and is single use.

**Phase 3, commands** (together with the assistant's phase 2, one implementation): a free command on a host through a new helper verb with a fixed argument vector; modes "ask", "safe auto" (the short checked list: `df`, `free`, `uptime`, `systemctl status`, `journalctl` with a line limit, `docker ps`) and a time-boxed release by the owner; root only one command at a time with its own confirmation. Needs its own review.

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
| 1 | switch, clients and keys in Settings, the endpoint, the seven read tools, history | Claude Code on the development machine lists the hosts and reads their state without a browser |
| 1b | pairing by code | a client is connected without anyone copying a key |
| 2 (built, see [below](#what-is-built-phase-2)) | proposals with push and the approval sheet, `logs_read` | an agent asks to restart a container; the owner taps *Erlauben* on the phone; the result comes back to the agent |
| 3 | commands (with the assistant) | see above; own review first |

## What is built (phase 1)

Settings, *KI*, *Zugang für KI-Agenten* (`mcp.js`); server in `src/JulOS.Frontend/Mcp/`, rules in `McpRules`, stores in `Data/McpClients.cs`, migration `029_mcp.sql` (028 is taken on another branch). Tests: `McpTests.cs`, `RouteSecurityTests`, `tests/frontend/mcp.test.mjs`.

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
- **Left out on purpose:** logs (phase 2), proposals and approvals (phase 2), commands (phase 3), pairing by code (phase 1b), a per-client rate setting, a stream (`GET /api/mcp/v1` answers 405).
- **Not verified:** Claude Code itself connecting to the endpoint (checked with `curl` only, see the report of the build), several users, a real agent on a real host (the tests use a fake agent in memory), the settings page on a real phone.

## What is built (phase 2)

Build plan: [MCP-PHASE2.md](MCP-PHASE2.md). Migration `030_mcp_proposals.sql` (table `mcp_proposals`, column `mcp_client_hosts.logs_free`), `Data/McpProposals.cs`, `Mcp/McpProposals.cs` (the three tools and the owner's side), `Mcp/McpProposalEndpoints.cs` (routes and the minute timer). Tests: `McpProposalTests.cs`, `tests/frontend/mcp.test.mjs`.

- **Level `propose`** is selectable per host in the settings (*Vorschlagen*). `read` and `propose` can read; only `propose` has the three tools below, and `tools/list` shows them only to a client with `propose` on at least one host. Any other client calling them gets `not_permitted`. `command` is still refused by the server. The host's own action level (`agents.control`) still decides: with `read` there, `action_propose` answers `not_permitted`.
- **`action_propose {host, action, target?, reason?, lines?}`:** the host must be one the client has `propose` on (else `host_not_found`). The server runs the checks of `prepare` (pause switch, level, agent version and capability, the agent's own word, the target in the list the agent reported) as the owner, **without issuing a confirmation**, then stores the proposal (`waiting`, 24 hours), writes the push message and answers `{proposal, state: "waiting", expiresAt}`. At most **5 waiting per client and 20 per user** (`too_many_proposals`). `power.reboot` and `power.poweroff` on the host JulOS itself runs on (recognised by its container or service) are `not_permitted`. The `reason` is cut to 200 characters, stripped of control characters and passed through `McpRedact`; the owner sees it marked as text from the agent.
- **`action_state {proposal}`:** only a proposal of this client (else `not_found`). State, times, and once a job exists: job state, progress, the last 20 output lines (through `McpRedact`), result code, `rebootRequired`.
- **`logs_read {host, target, lines}`:** `target` is a service unit or a container id, `lines` 10 to 200 (default 100). Without *Logs ohne Nachfrage* for that host (settings, per host, off by default, only with `propose`) it is a proposal like `action_propose` (`logs.unit` or `logs.container`). With it, the logs run at once through the action service as the owner would have started them (history entry with `via mcp:<client>`) and come back redacted, at most 40,000 characters (oldest lines first dropped), waiting up to 30 seconds for the agent.
- **The owner's side:** a push message ("KI-Agent fragt: …", see [PUSH.md](PUSH.md): sent even during quiet hours, because the owner is waiting) and an entry of kind `mcp.proposal` in the message list; a tap opens `#/mcp/proposal/<id>`, the sheet with host, action, target, the client, the reason and the same warning, tick or name field as the action sheet. The same list sits in the settings (*Offene Vorschläge*, and the last 20 decided). Routes (behind the session): `GET /api/mcp/proposals`, `GET /api/mcp/proposals/{id}`, `POST …/approve {acknowledged?, typed?, full?}` (needs the fresh second factor), `POST …/deny` (does not need it: it is the safe direction).
- **Approve** re-checks that the proposal is waiting, not expired and the client still active with `propose` on the host (else `cancelled`), reads the confirmation level, refuses without the tick or the typed name (`confirm_required`, `typed_mismatch`; the proposal stays `waiting` so the owner can tap again), then calls `PrepareAsync` and `RunAsync` of the action service **with the owner's session** in one request. Any other denial of the action service ends the proposal as `failed` with its code. A double tap is refused (`not_waiting`).
- **After the run:** the proposal goes `running`, then `ok` or `failed` (result code = the action's code). Chosen way: no hook in the action service; whoever looks (`action_state`, the lists) and a one-minute timer (`McpProposalWorker`, which also marks waiting proposals past 24 hours `expired`) copy the end of the job. If the job is gone from memory (server restart) the proposal becomes `failed` with `job_unknown`.
- **History:** `mcp_audit` gets `action_propose`, `action_state`, `logs_read` with the result code (`waiting`, `ok`, the refusal code); `host_audit` is written by the action service as always, with the owner as user and `via mcp:<client>` in the detail of `started`; the security history gets `mcp.proposal.approve|deny` with the proposal id and action, never output. The last 500 proposals per user are kept.
- **Left out on purpose:** commands (phase 3), pairing by code (phase 1b), approving from the agent's side (there is no such tool), cancelling a proposal by the agent.
- **Not verified:** the browser tests (`deploy/dev/e2e.sh` needs `/dev/fuse`), a real phone with push, a real Claude Code client.

## Not covered

No effort estimate. The assistant itself ([ASSISTANT.md](ASSISTANT.md)) is a separate plan that will use the same tools. This plan moves the order in [BACKLOG.md](BACKLOG.md) ("only fixes until the shared base"): the owner asked for it directly.
