# Decisions

Small decisions, one sentence each with its reason. Larger ones live on the page of their topic.

- 2026-11-30: Each app gets **one key at JulOS with scopes** the owner ticks (`ai`, later `notify`, `bindings`), because one place to see and revoke an app is simpler than several keys per app. Details: [AI-GATEWAY.md](AI-GATEWAY.md).
- 2026-11-30: JulOS **counts and limits AI use per person across apps** through an optional pseudonymous `X-AI-Person` label (22 to 64 characters, `A-Za-z0-9_-`, never a name or token), because a person using several apps should not get each app's full budget. Details: [AI-GATEWAY.md](AI-GATEWAY.md).
- 2026-11-30: Apps link to JulOS **by signing in once** (code flow with PKCE, the app fetches the keys with a one-time code), because pasting keys by hand is error-prone and keys should never pass through the browser. Details: [SCOPE-HUB.md](SCOPE-HUB.md), part (e).
