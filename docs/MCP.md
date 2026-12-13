# Access for AI agents: the tool door (stage 1 and the shared terminal released, stages 2 and 3 planned)

**Since part A6 ([AI-APP-PLAN.md](archive/AI-APP-PLAN.md)) JulOS has no door of its own for AI agents.** The agents (Claude Code and others) connect to the AI app (`ai`, repository `ai`), which holds their keys, end dates and history and serves `POST /api/mcp/v1` ([AI-GATEWAY.md](archive/AI-GATEWAY.md) says where the rest went). The AI app calls JulOS's **tool door** `POST /api/tools/v1` for the JulOS tools. Everything JulOS decides stays in JulOS: which host an agent sees and with which level, terminal sharing, rate limits, redaction and the history. This page describes that.

Status (2026-12-02):

| Stage | State |
|---|---|
| **1, read** (seven host tools, levels per host, history) | **released in 0.34.0**; the door through the AI app since 0.35.0, the own door with own keys removed in A6 |
| **Shared terminal** (four terminal tools, [MCP-TERMINAL.md](archive/MCP-TERMINAL.md)) | **released in 0.34.0** |
| **2, propose** (`action_propose`, `action_state`, `logs_read`, approval by the owner) | **built, not merged**: branch `claude/mcp-stufe-2-d721bf` (2026-11-26), written for the own door; it needs rework for the tool door |
| **3, commands** | planned, not built; needs its own security review first |

## Why

Today an agent that has to look at a host drives the JulOS web page in a browser, or gets a shell on the machine. Both are the wrong tool: the page is made for people, and a shell is far more power than "how full is the disk". The tool door gives the agent read access to exactly what the owner allows, and nothing else.

## What it is

```
Claude Code ──(key of the client)──▶ ai /api/mcp/v1 ──(key of the app, X-Tool-Client)──▶ JulOS /api/tools/v1 ──▶ host agents
                                                                                  │
                                                                                  └─ levels, shares, history: JulOS's own
```

- **Off by default.** One switch in Settings, *Zugänge für KI-Agenten*. While it is off the door answers `503 mcp_disabled`.
- **An access** is an AI client of the AI app, seen at JulOS as "über die KI-App: <name>" ([below](#the-tool-door-post-apitoolsv1)). It has no key of its own at JulOS and starts at level `none` on every host; the owner raises it in Settings. The keys of the clients are in the AI app.
- **The protocol** is MCP over HTTP with JSON-RPC, written by hand: here only `tools/list` and `tools/call` (the AI app answers `initialize` and `ping` itself).
- **A reasoned exception** to "every API needs a session": `ApiGuard` lets exactly this path through and the door checks the key of the app (scope `tools`). The route list test covers it.

## Levels per client and host

| Level | What the client may do |
|---|---|
| `none` (default) | the host does not exist for this client |
| `read` | the read tools below |
| `propose` (stage 2, not released) | read, and ask for an action; **the owner approves each one** |
| `command` (stage 3, plan) | read-only commands from the checked list run by themselves; everything else is a proposal |

A client can never raise its own level, change settings, manage keys, touch the pause switch, or see a stored password, a token or the server key. No tool exists for any of that.

## Tools

**Read tools (released in 0.34.0)** (everything the host page already shows, same data, same limits):

| Tool | Answer |
|---|---|
| `hosts_list` | the client's hosts: name, online, system, agent version, what the agent can do |
| `host_status` | load, memory, disks, restart needed, health (`sysinfo`) |
| `host_updates` | pending updates, how many are security updates |
| `host_services` | failed and listed services |
| `host_docker` | containers with image, state and Compose project |
| `host_history` | the last entries of the action history (codes only, as stored) |
| `alerts_recent` | the last push messages ([PUSH.md](archive/PUSH.md)) |


- **Not found:** a host outside the client's list answers exactly like one that does not exist.
- **Redaction:** every string in an answer goes through `McpRedact`: private key blocks, passwords in URLs, `Bearer` values, `name=value` and `"name":"value"` where the name sounds like password, secret, token, key or credential, known key shapes (`jos_…`, `sk-…`, `ghp_…`, JWT, AWS), long hex and long mixed-case base64 runs. A false alarm costs a word, a hit costs a secret. **For phase 2:** the filter for long hex runs also blanks container ids and image digests in `host_docker`; phase 1 can live with that, but phase 2 needs targets that go through the name from the list, or an exception for that one field. Container images that merely carry such a word (`password-manager:latest`) stay.
- **Shared terminal (released in 0.34.0):** four more tools (`terminals_list`, `terminal_read`, `terminal_send`, `terminal_wait`) for a terminal tile the owner shares with one client, with its own limit of 120 calls a minute; see [MCP-TERMINAL.md](archive/MCP-TERMINAL.md#as-built).
- **Left out on purpose:** logs (phase 2), proposals and approvals (phase 2), commands (phase 3), a per-client rate setting, a stream.

## Connecting an agent

1. In JulOS, *Einstellungen › KI*: link the AI app once ("KI-App verbinden"), and connect the AI app to JulOS with the right `tools` (in the AI app: *Connect to another app*, the address of JulOS, the right `tools`; JulOS's consent page ticks it).
2. In the AI app, make a client for the agent and add the AI app to the agent as its MCP server (the key is typed by the owner, never by an agent). The setup is in the `ai` repository (`docs/MCP.md` there).
3. The first call of a new client makes its access here; in Settings, *Zugänge für KI-Agenten*, the owner raises the level for the hosts it may read.

## Security

- **Same keys as the page.** Nothing here loosens the pause switch, the level of a host (`agents.control`), the agent's local word, the confirmation levels or the history. The agent is one more requester, never an approver.
- **The key** is the key of an app with the scope `tools`; it opens `/api/tools/v1` and nothing else. Wrong keys are limited per address before a key is checked; a rate limit per client.
- **What a tool returns** is capped (lines, characters) and passed through the redaction. Stored logins and the server key are never part of an answer.
- **Text from a host is data.** Container names, log lines and package names come from the machine and may be written by someone else. The AI app tells the agent so in its `initialize`; no tool acts on text found in an answer.
- **History.** Every call writes an entry (`mcp_audit`: client, tool, host, result code; never an argument's content or an answer).
- **What "read" gives away:** host names, addresses, container names and versions of everything the client may see. Give a client only the hosts it needs.
- **Tests** (security-critical, so automated): no key and wrong key, a blocked app key or client, a host outside the client's list is "not found", no tool for running or approving, no stored secret in any answer, the route list, one user sees nothing of another's hosts, clients and calls.

## The tool door (`POST /api/tools/v1`)

[AI-APP-PLAN.md](archive/AI-APP-PLAN.md) row A5: the AI app (`ai`) serves the agents' MCP door and takes the tools from sources, JulOS being the first. This is JulOS's side. JulOS's own door `/api/mcp/v1` with own keys was removed in A6.

- **Key and scope:** the call carries the key of an app (`Authorization: Bearer`) that has the new scope **`tools`** (a connect tick, pre-ticked when the app asks for it and the owner can untick it; a connect with only this tick is allowed: "Werkzeuge für KI-Agenten (über die KI-App)", asked for with `want=tools`; the key's owner is the person who ticked it). Without the scope: 403 `scope_missing`; blocked key: 403 `app_blocked`; wrong key 401 with the same per-address lockout as the other doors; the MCP switch off: 503 `mcp_disabled`.
- **Answers:** a JSON-RPC `result` or `error`, HTTP 200. Only refusals of the line carry another status: 401 `missing_key`/`invalid_key`, 403 `scope_missing` and `app_blocked`, 429, 503 `mcp_disabled`. Everything else (`bad_client`, `no_owner`, `too_many`, a blocked access, a bad body) is a JSON-RPC error with status 200.
- **Methods:** `tools/list` and `tools/call` only (anything else `method_not_found`). Tool names come without a prefix (the AI app adds `julos.`). The tools are `McpTools` and `McpTerminalTools`, run by the one request handling `ServeAsync`: levels per host, shares, 60 and 120 calls a minute **per client**, answer caps, redaction, the history.
- **Clients:** every call names its AI client: `X-Tool-Client` (1 to 64 characters `A-Za-z0-9_-`) and `X-Tool-Client-Name` (**URL-encoded**, decoded 1 to 60 printable characters), else the JSON-RPC error `bad_client`. The first call of a new id creates an access of kind **via the AI app** (table `mcp_clients`, `via_app_id` and `via_client`, no key hash): named "über die KI-App: <name>", level **none** on every host until the owner raises it in Settings, Access for AI agents (second factor as today). It appears there without key and end date and its name cannot be changed; the shared-terminal list offers it like the others; the history writes it with that name.
- **Blocking and removing:** blocking the app key (AI settings) makes the door refuse all its clients (403 `app_blocked`, also new ones) and ends their shared terminals; unlinking the app (or taking the tick away when it connects again) deletes its via-accesses and their shares; deleting the app's entry cascades.
- **Not changed:** the app key opens no other route.
- **Tests:** `McpToolDoorTests` (scope, key and switch, headers, a new client with none, levels, a terminal tool only for a shared via-client, blocking, removal, rate limit), `AppLinkTests` (the tick). Not verified: the AI app itself calling the door (it does not exist yet).

## Hub statements and approvals (B, built on the branch `claude/tool-statements`)

The tool door stays as it is for JulOS's own tools. For the tools of other apps (a to-do list) JulOS signs a short **statement** per call and holds the person's **approval** of writes: [TOOL-STATEMENTS.md](TOOL-STATEMENTS.md). What changed here: the door now accepts only **the AI app's key** (before, any app key with the scope `tools`; `403 not_ai_app`), and the new scope `statements` (given by JulOS to the AI app's key only, when that app connects or JulOS is linked to it; never a tick, never edited by hand) opens six more key doors under `/api/tools/v1`. Clients got a **kind** (`agent` or `assistant`), a **level per app** (none, read, propose; `mcp_client_apps`) and a **trust switch**. The pages for the person are not built yet.

## What is built

Settings, *KI*, *Zugang für KI-Agenten* (`mcp.js`); server in `src/JulOS.Frontend/Mcp/` (`McpToolDoor`, `McpGateway`, `McpTools`, `McpTerminalTools`, `TerminalShares`, `McpEndpoints` for the settings), rules in `McpRules`, stores in `Data/McpClients.cs`, migrations `029_mcp.sql`, `038_tools_scope.sql`, `040_ai_leaves_julos.sql` (A6: own keys and expiry gone). Tests: `McpTests.cs`, `McpToolDoorTests.cs`, `McpTerminalTests.cs`, `RouteSecurityTests`, `tests/frontend/mcp.test.mjs`.

- **Switch** (off by default, `mcp.enabled` in the instance settings). While off, `POST /api/tools/v1` answers `503` with `mcp_disabled`, before any key is looked at.
- **Settings** (`/api/mcp/...`, behind the session; every change needs the second factor and is written to the security history as `mcp.enable`, `mcp.disable`, `mcp.client.edit|block|unblock|delete`): the list of accesses with their hosts and levels, block, delete, the switch, the history. There is no way to make an access by hand or to give it a key: it comes with the first call of a client of the AI app.
- **Levels in this phase:** `none` (no row) and `read`. The column accepts `propose` and `command` already, but the server refuses to set them and treats any stored value other than `read` as no access.

## Phase 2 on the branch (not released)

Plan: [MCP-PHASE2.md](archive/MCP-PHASE2.md). Branch `claude/mcp-stufe-2-d721bf`, built 2026-11-26 on top of stage 1, **not merged**. Read from the branch, not run again for this page: migration `030_mcp_proposals.sql` (table `mcp_proposals`, column `mcp_client_hosts.logs_free`), the level *Vorschlagen*, the tools `action_propose`, `action_state` and `logs_read`, the routes `GET /api/mcp/proposals`, `GET /api/mcp/proposals/{id}`, `POST …/approve` (second factor) and `POST …/deny`, a one-minute timer that expires proposals after 24 hours, a push message that ignores quiet hours, the approval sheet and the list *Offene Vorschläge* in Settings, `via mcp:<client>` in the host history. Limits: 5 waiting proposals per client and 20 per user; reboot and power off of the machine JulOS itself runs on are refused. Tests: `McpProposalTests.cs` (backend, 295 lines) and `tests/frontend/mcp.test.mjs`.

What stands between the branch and a release: it is 129 commits behind `main`, and a trial merge conflicts in `README.md`, `docs/MCP.md`, `docs/SECURITY-REVIEW.md`, `PushPayload.cs`, `StepUpPolicy.cs`, `McpGateway.cs`, `McpJson.cs`, `McpTools.cs` (the terminal tools of 0.34.0 live there too), `alerts.js`, `i18n-errors.js`, `i18n/de.js`, `i18n/en.js`, `sw-push.js` and `sw.js` (the service worker version must be raised past the current one). Migration `030` is still free on `main`. The browser tests (`deploy/dev/e2e.sh`) and a real phone with push were never run for it.

## Not covered

No effort estimate. The assistant itself ([ASSISTANT.md](archive/ASSISTANT.md)) is a separate plan that will use the same tools. This plan moves the order in [BACKLOG.md](BACKLOG.md) ("only fixes until the shared base"): the owner asked for it directly.
