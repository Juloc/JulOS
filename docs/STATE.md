# State of JulOS (hand-over for a fresh chat)

Updated 2026-12-23 (dev VM). Older state: [history/STATE-2026-12-13.md](history/STATE-2026-12-13.md).

## Live
`ghcr.io/juloc/julos:1.0.1-dev.38` (base 2.0.1-dev.82 with the base branch `feat/desk-dev38` at c720857f: a group per remote computer in the taskbar, the remote window's title bar, the machines' marks; host agent 0.15.0) on the home server since 23 Dec. No migration since dev.35, so the way back is the image line on dev.37; an agent goes back by hand only (docs/HOST-AGENT.md). Tried before with the real Remote app 0.4.0-dev.2 and dev.1 on throwaway instances.

## dev
- **Next (branch `feat/store-new`):** the second look of the store (side list with Store, Installed, Administration; decision 150), waits for the owner's look at the preview. The next base lift must hold `feat/desk-dev38`, or the title bar of a remote window goes back.
- **1.0.1-dev.36 (replaced by dev.37 the same day):** base branch `fix/taskbar-full` at 93da42c0 on top of 2.0.1-dev.79 (not in a base tag yet; `base/COMMIT` names it): the flush taskbar (base 961) and what the Remote app needs in its window (decision 151, base 966). No new migration since dev.35. The next base lift must come from a base tag that holds this branch, or the taskbar goes back. The walkthrough's repaired window tests and the phone's swipe up from the bottom edge are on base `fix/desk-walk`, not in this version.
- **Since 1.0.1-dev.28 (untagged):** the lift to base 2.0.1-dev.67; branches go into `dev` only through `merge-dev.sh` of the agent rules (CLAUDE.md rule 11).
- **After 1.0.1-dev.18 (untagged):** host agent 0.14.2: an app with the hub right `agent` sets the agent's Wake-on-LAN targets (`PUT`/`DELETE`/`GET /v1/host/wol/targets`, file `wol-targets.json` in the state folder; decision 137, the owner's yes of 18 Dec), so the `wol nas <MAC>` line needs no hand step after an install; a name in the root-owned file stays fixed; at most 4 targets, private broadcast only. The NAS app sends the target on save (NAS v0.2.0-dev.11); the server link passes PUT and DELETE for the targets only. The machine page keeps and shows the word `wol` (it was dropped from the hello). Flow tests in `flows/` (sign-in, store-install, connect-app; green against base dev 3d51b2ec, need a base tag with the runner).
- **1.0.1-dev.13:** base 2.0.1-dev.45 (the second factor is optional for everyone, an invitation offers the passkey first, `PartAssemblies`); sign-in clients for foreign apps through the docker app's door, their messages and declared roles (decision 129).
- **1.0.1-dev.11 and 1.0.1-dev.12 (tagged, images built):**
  - dev.11: the session choice for the docker app's terminal (decision 121); only the owner gives the strong rights and `ai`, and the machine doors serve only people of the calling app (122); the docker app's door makes a code only for the stack's own address (123).
  - dev.12: standard OIDC clients for apps of other platforms (124); linking refuses an app whose base is too old (125); the start package `deploy/start/get.sh` (126) with Caddy's setup key and the nightly end-to-end run (128, green on a clean runner; the schedule fires only from main); the sign-in service step 1, a shared sign-in project and a second program `JulOS.SignIn`, not deployed (127, `docs/SIGNIN-SERVICE.md`).
  - Next: base `PartAssemblies` (base 791) replaces the linked sign-in pages; sign-in service step 2 (the copy command, own cookie names, the owner rule in the service); the setup page, the quiet hours and the diagnose page after the owner's look at the mockups; base slices for quiet hours, error reports, the passkey-first invitation and the optional second factor.
- **1.0.1-dev.9 and 1.0.1-dev.10:**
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
