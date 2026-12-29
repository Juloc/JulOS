# JulOS: start here

The home of the person's self-hosted apps: one desktop in the browser, one sign-in for every app, their machines at a glance, store, updates and backup.

Built on the shared framework. base version: **2.0.1-dev.172** (the copy in `base/`, never edited here).

**Read first:** [base/START.md](base/START.md) (how an app is built; until this copy has it, [base/RULES-INDEX.md](base/RULES-INDEX.md)), then [docs/STATE.md](docs/STATE.md) (what runs, what is open).

## Special here

- JulOS signs people in to every app: a fault locks everything out. Issuer addresses and ids never change (`docs/SIGN-IN.md`).
- `src/JulOS.Core` holds the sign-in code, `src/JulOS.SignIn` is the service of its own (`docs/SIGNIN-SERVICE.md`, not deployed).
- Other apps rely on its doors (sign-in, store link, notify, updates, hosts, agent, tools): change them only with their docs.
- The machine agent in `src/JulOS/AgentFiles` runs as root on machines: every change there is a security change.
- Backups are part of the app and are restore-tested (`docs/BACKUP.md`); rolled out after the other apps.

## Where things are

| Path | What |
|---|---|
| `src/JulOS` | the app: `Pages/`, `Service/`, `Logic/`, `Data/` by topic |
| `src/JulOS.Core` | sign-in library |
| `src/JulOS.SignIn` | sign-in service |
| `src/JulOS/AgentFiles` | agent and installers shipped to machines |
| `deploy/start` | one-command start package (`get.sh`) |

## Look up when needed

- [docs/ON-BASE.md](docs/ON-BASE.md): map of the app and the owner's answers
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): design; read by section
- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are
- [docs/SIGN-IN.md](docs/SIGN-IN.md), [docs/SIGNIN-SERVICE.md](docs/SIGNIN-SERVICE.md), [docs/PASSKEYS.md](docs/PASSKEYS.md), [docs/OIDC-CLIENTS.md](docs/OIDC-CLIENTS.md): sign-in
- [docs/STORE-LINK.md](docs/STORE-LINK.md), [docs/UPDATES-DOOR.md](docs/UPDATES-DOOR.md), [docs/HOSTS-DOOR.md](docs/HOSTS-DOOR.md), [docs/AGENT-DOOR.md](docs/AGENT-DOOR.md), [docs/MCP.md](docs/MCP.md): the doors other apps use
- [docs/BACKLOG.md](docs/BACKLOG.md), [docs/IDEAS.md](docs/IDEAS.md), [docs/VISION.md](docs/VISION.md), [docs/SECURITY-REVIEW.md](docs/SECURITY-REVIEW.md), [docs/LESSONS.md](docs/LESSONS.md): order, ideas, vision, security, mishaps
