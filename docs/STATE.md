# State of the move onto the base (hand-over for a fresh chat)

Updated 2026-12-10. The new JulOS lives in `next/` (base copy 2.0.0-dev.61, synced with `--head`: no tag yet). Details per step: [ON-BASE.md](ON-BASE.md); decisions: `next/docs/DECISIONS.md` (1-87).

## Done (on `dev`)
- Step 0 map, step 2 skeleton (PR 121, 122).
- Step 3 accounts + sign-in centre: import (3a), issuer (3b), apps/roles (3c), invite + registration per app (3d/3e), security review `next/docs/SECURITY-REVIEW-3.md` (PR 124-126, 128).
- AI tool approvals incl. "for this chat" and the chat-end door (PR 127, 129).
- Step 4 app links, install codes, store via docker-app, import of links (PR 130, 131).
- Vault (scope `vault`, PR 134, `next/docs/VAULT.md`); step 6a machines + agent link at the old paths + import of hosts/agents, 6b scope `hosts` (PR 135, `next/docs/HOSTS-DOOR.md`); 6c agent door, scope `agent`, forwarded blindly (`next/docs/AGENT-DOOR.md`, decisions 57-59). All JulOS doors take the person as `X-JulOS-Person`.
- Step 5 desktop (decisions 60-69): `/` is the desk (base 2.0 shell: windows, dock, search, switcher, bell, widgets), the old start list is `/apps`; `POST /api/apps/notify` (CONTRACT-04 hub side, scope `notify`) delivers through the base's Notifier; an AI approval request notifies the person; widgets of linked apps from their `/api/about` (worker, 5 min); no own widgets (owner, 2026-12-08).
- Step 9a backup (decisions 70-81, `next/docs/BACKUP.md`): daily dump to `/backup` (+ `.sha256`), retention, second target = a mounted folder (no SFTP), recovery key, weekly restore test in a scratch schema, page `/settings/backup`, command `backup create|restore` (nothing changes until every sealed value opens: `SealedColumns`).
- Step 9b settings of the old JulOS on the import (decisions 82-87, `next/docs/IMPORT-SETTINGS.md`): one map, new rules as the gate, unknown keys listed, wallpapers counted (base gap).
- Base 2.0.0-dev.27 (now dev.61): tiles of other apps show their real icon (`DeskOptions.AppIcons`, decision 64).
- Tests: 317 green against a throwaway PostgreSQL 16 (`BASE_TEST_DB`). Never run: a browser, Docker, the walkthrough, real apps.

## New cut (owner, 2026-12-07)
JulOS stays small: accounts, sign-in, desktop, store, list of machines + agent enrolment, AI approvals, and a NEUTRAL encrypted store ("vault") per person and app that does not understand its content (new fields never need a JulOS update).
Separate base apps, each its own repo and chat: **files** (explorer), **remote** (remote desktop + terminal, takes the SSH.NET exception), **rechner** (task manager, health, host updates with a snapshot first). App updates stay in docker-app.
Dropped from JulOS: step 7 (remote), step 8 (files; the built code is NOT merged, kept as patches for the files app outside the repo), the host part of step 6.
Agent path built as recommended (through JulOS, forwarded blindly); the owner card on it was still open on 2026-12-07.

- Step 10 rehearsal done 2026-12-10 on the dev machine (everything removed afterwards): newest production backup (old 0.37.0; no `.sha256`, plain `secret.key` beside the dumps) restored with the old image (275 rows, 7 passwords open), `import-accounts` ok (1 person, 10 codes, 40 history lines, 4 machines, 3 agents; connections go to the vault later; no sign-in apps, `oidc.issuer` unset), new server healthy, a throwaway account (emergency access) signed in with password + code in Chromium, the owner's TOTP secret opens with the new key, new backup restored into a third database (sealed 2 of 2). Rootless Docker there: own network, files for uid 1654.

## Next in JulOS
1. Step 11 switch is DONE: the new JulOS runs on the home server since 2026-12-10 (live image of `dev` 6b749d93, base 2.0.0-dev.64); the old 0.37 still runs beside it for the way back (SWITCH.md C, 14 days). Files, Remote and To-Do are linked by hand, not yet through the store. An app in a desk window now signs in through the hub (decision 90, base 464; checked by the owner on his phone, 2026-12-11). Next: a real one-click install from the store (owner, 2026-12-10: apps come only that way), 12 phone home.
2. Unchecked so far: the backup page in a browser, `/backup` mount and `CREATE SCHEMA` right of the real database user (restore test), a real `backup restore` in the container; the desk in a browser (windows, switcher, phone launcher, real frames and widgets of other apps), other apps' icons (all tiles use JulOS's icon: base gap), `HubMessageFlusher` against the notify door, a browser look at `/hosts` (375/wide, light/dark, no script), the walkthrough and `base/tools/check.sh` (needs Docker, dev machine), a real `julos-agent.py` against the new link and the agent door.
