# State of JulOS (hand-over for a fresh chat)

Updated 2026-12-16 (dev VM). Older state: [history/STATE-2026-12-13.md](history/STATE-2026-12-13.md).

## Live
`ghcr.io/juloc/julos:1.0.1-dev.8` (base 2.0.1-dev.35) on the home server since 15 Dec 21:39 UTC, deployed by the coordinator (healthy, no errors, migration 019 ran); way back: 1.0.1-dev.7. The same evening went live: dev.5 (tile store, live install progress, decisions 116 and 679), dev.6 (base dev.33 with "Really?" instead of the proof, decision 117; store Connect, one-tap Install and Connect, declared rights, decision 118), dev.7 (base dev.35: new apps appear on the desk wall, base 773; app icons on the tiles), dev.8 (Connect at the plain name, re-link at the stack address, the app's about `connect` block, `data_left`, decision 119). Open on the server: KI is linked at ai-2 (moves with one Connect once docker-app routes it to ai); Pages waits for docker-app dev.17 and Caddy's adopt. Before: `ghcr.io/juloc/julos:1.0.1-dev.4` (base 2.0.1-dev.25; silent hub sign-in, the framed app's sign-in window keeps its opener, decision 115) on the home server since 15 Dec 09:10 UTC, deployed by the coordinator (healthy, no errors in the log; live COOP checked on `/oidc/authorize`); way back: `docker-compose.yml.bak-1.0.1-dev.3`. Not yet tried by a person: an app in a cross-site window of the desk (Finanzen) signing in through its popup. Before: 1.0.1-dev.3 (base 2.0.1-dev.22, session fix, decision 114), 1.0.1-dev.2 (the AI one-click side, decision 113), 1.0.1-dev.1 (store fixes, decision 112), 1.0.0 (base 2.0.0) since 13 Dec 15:07, owner's yes; the daily backup lands in `/data/backup`. The old 0.37 container still runs beside it (way back, SWITCH.md C).

## dev
- **1.0.1-dev.9 (live) and 1.0.1-dev.10 (tagged, image built, waiting for the deploy):**
  - dev.9: Connect takes only the host of a job that succeeded; one tap replaces a link made another way at the stack's own address (decision 120); an agent's hello takes its locks in the order of a host's delete (the flaky AgentLinkTests).
  - dev.10: base 2.0.1-dev.38 (an install.json of the same hub re-links a running app, base 777); docker-app's link-code door and link-state; the right `install`; the Grant tap through base `ConnectStore.WidenAsync` with JulOS's `IDeclaredScopes` (decision 119, base 776).
  - Open on the server: KI linked at ai-2 until Connect at ai succeeds; Pages to be connected at pages. Both need their apps on base dev.38 (AI 0.6.0-dev.3, Pages 1.0.1-dev.1).
  - Open, low priority: refuse `install` at consent for other origins with a stable code (needs the request origin in base's CheckExtras).
- **1.0.1-dev.5 to 1.0.1-dev.8 (15 Dec evening):** the store rounds above, each green on GitHub before its tag. In progress: the link-code door and link-state for docker-app's MCP tools (branch feat/store-link-door, docs/STORE-LINK.md), and the one-tap grant of strong rights on a tile. Known flaky: `Hosts.AgentLinkTests.Removing_the_agent_or_deleting_the_machine...` (failed once on GitHub, passes locally; TEST-01, needs its own fix).
- 1.0.0 + decision 106 + the six review-fix slices + base **2.0.1-dev.10** (since 13 Dec 23:10: desk snap, smooth motion, icons in any cell, base decisions 735-737), **no stopgap** (base's public `ToolArgs.Fingerprint`) + the restore in two halves (decision 108) + JulOS keeps its own agent (decision 107).
- Evening 13 Dec: an uninstall takes the link back only when its job has succeeded (SD-06, decision 109); the AI app's **suggestion cards** (`kind: "card"` on `/api/tools/v1/proposals`, statement `via: "card"`, decision 110, `docs/TOOL-STATEMENTS.md` section 10) and the unused columns `tool_proposals.stp`/`.notified` dropped (migrations 016, 017). Each branch green on GitHub before the merge.
- A desk window of JulOS's own pages (app id `julos`) the person left open comes back after a reload, only at the path of a tile they have or below it (SEC-02; `DeskPlaces.IsOwnPlace`, 14 Dec).
- Cards: each person's switch "KI-Vorschlagskarten sofort bestätigen" (setting `tools.cards`, on by default, page `/settings/ai-julos`, decision 111): off = the press waits under the approvals. Looked at 14 Dec at 1440 light and 375 dark: the tab "JulOS" first in the AI area, the switch saves.
- Looked at 14 Dec on a local container with base dev.10: at 1440 light and dark, windows open, snap to an edge and a corner, the snap picker under maximise, an icon dragged to a cell; the icon cell, a snapped window and its state survive a reload. At 375 light and dark: the home grid with dock and search; a tap opens the page. Not checked: the window motion by eye (a still picture cannot show it); the browser pane refuses a service worker (`/sw.js` answers 200), the walkthrough on GitHub has no such error.
- **1.0.1-dev.2 (14 Dec night): the AI app installs with one click** (decision 113, contract with the AI chief): the store's code for catalog id `ai` carries `aihost` (never `ai`) and its grant sets `tools.ai_origin`; `POST /api/ai/v1/handover` takes the AI app's `apps.manage` key (sealed connection); `GET /api/tools/v1/apps` lists the tool targets; discovery names `julos_ai_azp`. Green on GitHub (run 49404415877). Not tried against the real AI app; the AI side waits for a base tag (statement-only calls at the apps' tool doors, base chief).
- **1.0.1-dev.4 (15 Dec morning):** base **2.0.1-dev.25** (silent hub sign-in, base decision 758; an app in a cross-site frame signs in through a popup and a partitioned cookie, 759; a local sign-out holds) and JulOS keeps that popup's opener: `OpenerPaths = [/oidc/authorize]`, `KeepOpener` on the authorize door (decision 115). Green on GitHub (run 49502518105).
- **1.0.1-dev.3 (15 Dec night):** base **2.0.1-dev.22** (a session renews only on a top-level page load, base decision 750, found here; the apps' tool doors take JulOS's statement alone with `azp` pinned to `julos_ai_azp`, 751-753; actions in the top bar, 748) and a prompt=none authorize from another site is bounced once before `login_required` (decision 114, for base's coming silent hub sign-in). Green on GitHub (run 49415179208).
- New `docs/VISION.md` and `docs/SCOPE.md`; rule 3 of CLAUDE.md follows C-14 (a missing part is built in base, no copies here).
- Owner's rules of 13 Dec (core 2.3): the check blocks only on build, tests, security; full tests run on GitHub, never the full check.sh on the VM; the desk may use script freely.

## Follow-ups (not done)
- Cards: the AI app must send `X-Tool-Client` for its assistant client with level `propose`. Not tried against the live AI app.
- HAD-03: close the agent link after the commit (base `SqlTx.AfterCommit`).
- Restore: the dump header carries migration ids only; `drop schema` does not keep grants.
- Icons: the owner rejected two mockups; a designer agent of the coordinator has the icon design now.

## Next
1. Global search J1-J3 after base B1/B3 (base `docs/PLAN-SEARCH.md`).
2. The new icons once the owner picks a design.

Release: needs the owner's yes in the coordinator's bundled round.

## Only on the dev PC (not on GitHub)
Two old local branches from before the root move, `claude/integr-m0` (1 commit) and `claude/mcp-stufe-2-d721bf` (8 commits): not pushed, their commits carry a private author address (C-06); likely superseded, look before deleting. Outside the repository: the walkthrough pictures (`~/.local/share/base-walkthrough/julos/`), check logs (`~/.cache/base-check/`), the scratch scripts of this chat. Access used: ssh to the server (key on the PC) and `gh` login (names only).
