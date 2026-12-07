# State of the move onto the base (hand-over for a fresh chat)

Updated 2026-12-07. The new JulOS lives in `next/` (base copy 2.0.0-dev.21). Details per step: [ON-BASE.md](ON-BASE.md); decisions: `next/docs/DECISIONS.md` (1-40).

## Done (on `dev`)
- Step 0 map, step 2 skeleton (PR 121, 122).
- Step 3 accounts + sign-in centre: import (3a), issuer (3b), apps/roles (3c), invite + registration per app (3d/3e), security review `next/docs/SECURITY-REVIEW-3.md` (PR 124-126, 128).
- AI tool approvals incl. "for this chat" and the chat-end door (PR 127, 129).
- Step 4 app links, install codes, store via docker-app, import of links (PR 130, 131).
- Tests: 219 green against a throwaway PostgreSQL 16 (`BASE_TEST_DB`). Never run: a browser, Docker, the walkthrough, real apps.

## New cut (owner, 2026-12-07)
JulOS stays small: accounts, sign-in, desktop, store, list of machines + agent enrolment, AI approvals, and a NEUTRAL encrypted store ("vault") per person and app that does not understand its content (new fields never need a JulOS update).
Separate base apps, each its own repo and chat: **files** (explorer), **remote** (remote desktop + terminal, takes the SSH.NET exception), **rechner** (task manager, health, host updates with a snapshot first). App updates stay in docker-app.
Dropped from JulOS: step 7 (remote), step 8 (files; the built code is NOT merged, kept as patches for the files app outside the repo), the host part of step 6.
Open owner card: how the apps reach the agents (recommended: the agent keeps its one link to JulOS, JulOS forwards blindly).

## Next in JulOS
1. Reduced step 6: list of machines, agent enrolment and link (old protocol unchanged), scope `hosts` for apps, the agent path (per the card).
2. Vault (scope `vault`): GET/PUT/DELETE `/api/vault/v1/{key}` per person and app, encrypted, limits, version check.
3. Step 5 desktop, then 9 settings/backup, 10 rehearsal, 11 switch (only with the owner's yes), 12 phone home.
