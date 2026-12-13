# State of JulOS (hand-over for a fresh chat)

Updated 2026-12-13 21:00 (dev VM). Older state: [history/STATE-2026-12-13.md](history/STATE-2026-12-13.md).

## Live
`ghcr.io/juloc/julos:1.0.0` (base 2.0.0) on the home server since 13 Dec 15:07, owner's yes. Backup before; the daily backup lands in `/data/backup`; way back `docker-compose.yml.bak-dbc69754` in the stack folder. The old 0.37 container still runs beside it (way back, SWITCH.md C). Not checked on live: a real sign-in and the desk in a browser (the owner looks). Deploys go through the coordinator.

## dev (technically done for the next release round)
- 1.0.0 + decision 106 + the six review-fix slices of 13 Dec + base **2.0.1-dev.4** + **no stopgap left** (`ToolArguments` gone, the base's public `ToolArgs.Fingerprint`) + the restore in two halves (decision 108, base 606) + decision 107 (JulOS keeps its own agent; Rechner's agent is not shipped).
- Full check after the sync: build, file rules, page budgets, tests green; walkthrough one fault: base's own `/base/catalog/desk` 101.1 kB over 100 kB (base's to fix; report-only under the owner's new rules of 13 Dec). Pages looked at 375 / wide, light / dark: no-access, AI request, store, machine, backup. The backup page's restore test shows "failed" in the walkthrough only: `walkthrough-seed.sql` holds made-up sealed values.
- `oidc/signed-out?client_id=...` measured 40 ms once (named, not red); not seen again.
- New `docs/VISION.md` (the family system) and `docs/SCOPE.md` (owner 13 Dec).
- Owner's course change of 13 Dec: the check blocks only on build, tests and security; the desk may use script freely; apps build a missing base part themselves and hand it over once two apps need it.

## Follow-ups (not done)
- SD-06: an uninstall that fails afterwards leaves the app unlinked (revoke after the job succeeds, `InstallPoll`).
- HAD-03: close the agent link after the commit (base `SqlTx.AfterCommit`).
- TOOLS: columns `tool_proposals.stp` and `.notified` unused (drop in a later migration with `scripts/walkthrough-seed.sql`); `ToolSigner.Stp` always false.
- Restore: the dump header carries migration ids only (this version's checksums stand in); `drop schema` does not keep grants (fine while the app role owns the schema).
- CLAUDE.md map: new services (`RequestAppAccess`, `ReadAskState`, `AppJoin`, `BlockToolClient`, `DeleteToolClient`, `ForgetKeyCopy`, `ReadRequestNotices`, `MarkRequestAnnounced`, `AiEntryMarks`) and gone ones (`SignToolStatement`, `ApproveDangerousToolCall`); DECISIONS 25/31 and LESSONS still name the second factor.

## Next
1. AI suggestion cards (contract agreed with the AI chief: `POST /api/tools/v1/proposals` kind `card`, statement claim `via:"card"`, base decision 612).
2. Global search J1-J3 after base B1/B3 (base `docs/PLAN-SEARCH.md`).
3. A more fluid desk (script allowed).

Release: needs the owner's yes in the coordinator's bundled round. Owner questions open: none.

## Only on the dev PC (not on GitHub)
Two old local branches from before the root move, `claude/integr-m0` (1 commit) and `claude/mcp-stufe-2-d721bf` (8 commits): not pushed, their commits carry a private author address (C-06); likely superseded, look before deleting. Outside the repository: the walkthrough pictures (`~/.local/share/base-walkthrough/julos/`), check logs (`~/.cache/base-check/`), the scratch scripts of this chat. Access used: ssh to the server (key on the PC) and `gh` login (names only).
