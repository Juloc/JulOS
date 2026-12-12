# Plan: two agents per machine (owner, 11 Dec 2026)

The owner wants two agents on a machine with a desktop: one in the person's desktop session (window bar, programs, clipboard, photo, file) and one as a system service (the machine: system values, updates, logs, services, Docker, disks, reboot, files as root). Since agent 0.7.0 one agent did both, and the installer refused a second one (`docs/HOST-AGENT.md` in the repository root, "One agent per machine"; `docs/SECURITY-REVIEW.md` line ~105).

## Why this is also safer

With one agent, the desktop agent runs as the person's user without the service's sandbox and owns the root helper's socket, so any program of that user can ask the root helper for what the permission file allows. With two agents the desktop agent has **no** host role: it never answers `/v1/host/*` and never reaches the root helper; only the sandboxed system service does.

## The model

- A machine (`hosts` row) has up to **two agents**, each with a **role**: `host` (system service) and `desktop` (the session). Table `agents`: primary key `(host_id, role)`, column `role text not null default 'host' check (role in ('host','desktop'))`; `agent_codes` gets the same `role` column. New migration `011_agent_roles.sql`; existing rows: an agent whose `caps` contain `desktop` becomes role `desktop`, every other one `host`.
- `AgentLinks` keys its links by `(hostId, role)`. `Get(hostId, userId)` becomes `For(hostId, userId, path)`: a path under `/v1/host/` goes to the `host` link; every other path (`/v1/windows`, `/v1/apps`, clipboard, photo, file, mode) goes to the `desktop` link. **Fallback for the old one-agent installs (0.7 to 0.13):** when the wanted role has no link, the other link is used if its `caps` contain the needed word (`host` for `/v1/host/*`, `desktop` for the rest). So nothing breaks before a machine is moved.
- `Status(hostId)` reports both links (`host`, `desktop`), and the host page shows two lines in its Agent section: "System" and "Desktop", each with version, since, words. `hostSupport` keeps its meaning, taken from whichever link answers host requests.
- Agent enrolment: a code is made for a role; `POST /api/agent/enroll` (whatever its current path is) stores the token for `(host, role)`. A second enrolment of the same role replaces that role's token (as today for the single agent); it never touches the other role.
- Agent update (`AgentUpdater`, `auto_update`, `control`): per agent row, unchanged in meaning.

## The agent (`src/JulOS/AgentFiles/julos-agent.py`, version 0.14.0)

- A new start option `--role desktop|host`. In role `desktop`: caps are only `desktop`; requests under `/v1/host/` answer `403 not_permitted` with `role: desktop`; the root helper is never opened. In role `host`: as today's host mode. Without `--role` the agent behaves exactly like 0.13 (one agent, both) so an installed agent that self-updates keeps working.
- `hello` sends `role`.

## The installer (`install-agent.sh` and the scripts it calls)

- On a machine with a desktop it installs **both**: the system service in role `host` (the existing host install, sandboxed) and the session autostart in role `desktop` (the existing desktop install), with two one-time codes from one flow (the app makes both codes and puts both into the one command line, `--code-host … --code-desktop …`).
- The refusal "two agents per machine" goes; instead: an old single agent (desktop mode answering host requests) is switched to role `desktop` (its autostart line gets `--role desktop`), and the system service is added. The permission words (`--allow`) go only to the system service.
- On a machine without a desktop: only role `host`, as today.

## The app (host page, Agent section)

- One flow stays ("Agent koppeln", text `host.pair`): the ticks as today; a machine with a desktop gets both agents from the one command. The section shows two lines (System, Desktop) with their state. No new pages.

## Remote

Remote reaches the window bar through JulOS's agent door; the door picks the `desktop` link by path, so Remote needs no change. `docs/AGENT-MOVE.md` in the Remote repository waits for this plan; when it is built, the Remote chat rewrites those steps for two agents.

## Steps (one commit each)

1. Migration `011_agent_roles.sql`, `HostStore`/`AgentCredentials` with roles, codes with roles; tests for the role routing and the fallback (pure logic in `AgentForwardRules` or a new `AgentRoute`).
2. `AgentLinks` keyed by `(hostId, role)`, `For(hostId, userId, path)`, `Status` with both; every caller (`HostDoors`, `ForwardServices`, `AgentDoorServices`, `HostServices`) moved to it.
3. Agent 0.14.0 `--role`, hello `role`, desktop role refuses `/v1/host/*` and never opens the helper; `AgentRelease` knows 0.14.0.
4. Installer: both roles on a desktop machine, the switch of an old single agent, codes per role; the app's command with both codes.
5. Host page: two lines in the Agent section (texts de/en).
6. Docs: `docs/HOSTS.md` / `AGENT-DOOR.md` here and `docs/HOST-AGENT.md` in the repository root ("One agent per machine" becomes "Two agents on a desktop machine"), `SECURITY-REVIEW-3.md` note, decision 93, CHANGELOG.

## Not in this plan

Moving the owner's machines (he runs the installer himself with his sudo password); the old JulOS 0.37 agent tools (`tools/julos-agent.py` in the repository root stay as they are).
