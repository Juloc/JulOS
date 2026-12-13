# Scope: what JulOS builds now

One page. The direction is [VISION.md](VISION.md); this page says what JulOS works on today and wins when the two disagree. The state of the day is [STATE.md](STATE.md), the map of the move to base is [ON-BASE.md](ON-BASE.md). Older scopes are in git history.

## What JulOS is
The family's desktop and its sign-in centre, on base. 1.0.0 runs live since 13 Dec 2026.
- **Desktop:** `/` is a desktop in the browser (apps and JulOS's own places as windows, the launcher on the phone). Script is welcome here where it makes the desk fluid (owner, 13 Dec).
- **Sign-in centre:** one sign-in for every app (OIDC), roles per app, invitations, requests to join, the owner's administration (`/centre`).
- **AI door:** the AI app reaches an app's tools only through JulOS: hub statements, approvals by the person (`/approvals`), a yes for a chat.
- **App links and store:** apps link to JulOS with an install code; the store installs, reinstalls and removes apps through docker-app.
- **Machines:** the owner's PCs and servers with JulOS's own agent (two agents per machine with a desktop, decisions 93 and 107) until the Rechner app takes them over.
- **Messages and backup:** apps send notices through JulOS; a daily backup with a restore test and a recovery key.

## Now
1. Finish the 13 Dec review fixes: the restore of an older dump in two halves (base decision 606); the open follow-ups in STATE.md (an uninstall that fails afterwards, closing the agent link after the commit, unused columns of `tool_proposals`).
2. AI suggestion cards (`POST /api/tools/v1/proposals` kind `card`), as agreed with the AI app.
3. Global search, for people and the AI with the same rights, once base has its parts (base `docs/PLAN-SEARCH.md`).
4. A more fluid desktop, with script where it helps.

## Not now
New apps or places beyond the list above; a Windows or macOS agent; anything that needs a new container or service (ask the owner first). New ideas go to [IDEAS.md](IDEAS.md).
