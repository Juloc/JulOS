# State of JulOS (hand-over for a fresh chat)

Updated 2026-12-13 18:00. Older state: [history/STATE-2026-12-13.md](history/STATE-2026-12-13.md).

## Live
`ghcr.io/juloc/julos:1.0.0` (base 2.0.0) on the home server since 13 Dec 15:07, owner's yes. Backup before; the daily backup lands in `/data/backup`; way back `docker-compose.yml.bak-dbc69754` in the stack folder. The old 0.37 container still runs beside it (way back, SWITCH.md C). Not checked on live: a real sign-in and the desk in a browser (the owner looks).

## Branches
- `dev`: 1.0.0 + the decision-24 stopgap removed (`tool_apps` dropped, decision 106) + the reviews of 13 Dec (`docs/reviews/`, 69 confirmed findings, fix list `2026-12-13-FIXES.md`).
- `dev` also holds the six fix slices of 13 Dec (store SD, links/notify LVN, hosts/agent door HAD, backup/import BIH, AI approvals TOOLS incl. no second factor for dangerous approvals (base decision 575), sign-in HA incl. the owner's button "Zugang anfragen"), merged from `bundle/review` at 17:55. Quick check green (build, file rules, page budgets, tests). **Not run: the full check with walkthrough** (no time before the move) and no browser look.
- `fix/review-{store,links,hosts,backup,tools,hub}`: the single slices, in `dev` now; delete them (and `bundle/review`).
- Older remote branches (`claude/*`, `agent/*`, `system-apps`, `two-agents`, ...) are from before the root move; not looked at today.

## Not done in the slices (follow-ups)
- SD-06: an uninstall that fails afterwards leaves the app unlinked (the link is revoked when docker-app accepts the job). Proper fix: revoke after the job succeeds (`InstallPoll`).
- HAD-03: close the agent link after the commit: waits for base `SqlTx.AfterCommit` (base dev.5).
- TOOLS: columns `tool_proposals.stp` and `.notified` are unused (drop in a later migration together with `scripts/walkthrough-seed.sql`); `ToolSigner.Stp` always false.
- CLAUDE.md map: new services (`RequestAppAccess`, `ReadAskState`, `AppJoin`, `BlockToolClient`, `DeleteToolClient`, `ForgetKeyCopy`, `ReadRequestNotices`, `MarkRequestAnnounced`, `AiEntryMarks`) and gone ones (`SignToolStatement`, `ApproveDangerousToolCall`); DECISIONS 25/31 and LESSONS still name the second factor (BIH-12, TOOLS).
- No browser look at 375 px / wide, light / dark of the changed pages (approvals, no-access page, backup, store, hosts).

## Next
1. Full check with walkthrough on `dev` (devq); look at the changed pages at 375 px / wide, light / dark.
2. AI suggestion cards (contract agreed with the AI chief: `POST /api/tools/v1/proposals` kind `card`, statement claim `via:"card"`, base decision 612 in dev.4).
3. Base v2.0.1-dev.4 (planned ~20:00): sync; switch to the public `ToolArgs.Fingerprint` and delete `src/JulOS/Logic/Tools/ToolArguments.cs` + its test (**the last stopgap**); restore order fix (606); the phone-pill walkthrough fix (609).
4. Rechner tag `v0.2.0-dev.1` (agent 0.17.0, all AP fixes; installer needs Python 3.9, process actions kernel 5.3+, helper unit `--agent-uid`; installer never run as root): ship `rechner-agent.py` in `AgentFiles` and the installer in one step.
5. Global search J1-J3 after base B1/B3 (base `docs/PLAN-SEARCH.md`).

**No release until the stopgap is gone (owner, 13 Dec).** Dev pre-releases allowed. Owner questions open: none.

## Only on the dev PC (not on GitHub)
Two old local branches from before the root move, `claude/integr-m0` (1 commit) and `claude/mcp-stufe-2-d721bf` (8 commits): not pushed, their commits carry a private author address (C-06); likely superseded, look before deleting. Outside the repository: the walkthrough pictures (`~/.local/share/base-walkthrough/julos/`), check logs (`~/.cache/base-check/`), the scratch scripts of this chat. Access used: ssh to the server (key on the PC) and `gh` login (names only).
