# Decisions

Small decisions, one sentence each with its reason. Larger ones live on the page of their topic.

- 2026-11-30: Each app gets **one key at JulOS with scopes** the owner ticks (`ai`, later `notify`, `bindings`), because one place to see and revoke an app is simpler than several keys per app. Details: [AI-GATEWAY.md](AI-GATEWAY.md).
- 2026-11-30: JulOS **counts and limits AI use per person across apps** through an optional pseudonymous `X-AI-Person` label (22 to 64 characters, `A-Za-z0-9_-`, never a name or token), because a person using several apps should not get each app's full budget. Details: [AI-GATEWAY.md](AI-GATEWAY.md).
- 2026-11-30: Apps link to JulOS **by signing in once** (code flow with PKCE, the app fetches the keys with a one-time code), because pasting keys by hand is error-prone and keys should never pass through the browser. Details: [SCOPE-HUB.md](SCOPE-HUB.md), part (e).
- 2026-12-01: The app link is **one shared *connect* protocol** for app to hub and app to app (`/connect`, `POST /api/connect/token`, `DELETE /api/connect/me`, issuer in the callback), agreed with the base chief, because every app should connect the same way. Details: [SCOPE-HUB.md](SCOPE-HUB.md), part (e).
- 2026-12-01: The owner answered the 16 decisions of the system plan (docker app with a filtered Docker socket, shared Postgres per app choice, everything updates by itself with backup and automatic way back, `ai` as its own system app with everything AI, public images, tools by allow-list, family access prepared now, and more), because JulOS should install and run everything. Details: [SYSTEM-PLAN.md](SYSTEM-PLAN.md), sections 2 and 12.
- 2026-12-01: The `ai` app (everything AI) is built now on base 1.0, before the hub's AI parts in JulOS, and the JulOS core stays on its own code for now, because the owner wants AI as its own system app first. Plan: [AI-APP-PLAN.md](AI-APP-PLAN.md).
- 2026-12-02: JulOS 0.35.0 is released after a final full test run and the e2e core on the release commit (owner: "Yes, after final checks"), because the desktop items, connect and the link to the ai app are ready.
- 2026-12-02: An app may have one marked helper container (sidecar), because a program with its own runtime belongs in its own locked box (owner's yes to the base wording).
- 2026-12-02: Messages from apps (notify) are built now; each person chooses per app whether its notices come through JulOS or from the app's own installed web app, because every app can be a PWA of its own.
- 2026-12-02: The 44 px touch area stays, because missed taps on the phone cost more than the freedom of smaller targets.
- 2026-12-02: Docker app answers: repository `docker-app` until the old repository retires; no release signature; the backup tool decided later (until then bundles stay unencrypted on the machine); the second copy in the house first, outside later; updates that cannot go back wait for the owner's yes; the root helper updates only by the one line; D0 starts now.
